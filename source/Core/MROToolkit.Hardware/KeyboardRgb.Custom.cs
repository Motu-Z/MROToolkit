using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using MROToolkit.Helpers;

namespace MROToolkit.Hardware;

/// <summary>用户自定义效果（本地自定义模式 500–519）：层引擎 + 合成循环 + customMode 解析。</summary>
public partial class KeyboardRgb
{
	internal const int CustomModeBase = 500;
	internal const int CustomModeSlots = 20;

	private readonly List<UserEffect> _userEffects = new();
	private readonly object _userEffectsLock = new();
	private bool _userEffectsLoaded;
	private string? _userEffectsError;
	private string? _customModeId;

	internal static bool IsCustomMode(int mode) => mode >= CustomModeBase && mode < CustomModeBase + CustomModeSlots;

	internal string CustomEffectsPath
	{
		get
		{
			if (_configPathOverride != null)
			{
				string full = Path.GetFullPath(_configPathOverride);
				string? directory = Path.GetDirectoryName(full);
				return Path.Combine(string.IsNullOrEmpty(directory) ? "." : directory, UserEffectStore.FileName);
			}
			return UserEffectStore.DefaultPath();
		}
	}

	internal IReadOnlyList<UserEffect> UserEffects
	{
		get
		{
			lock (_userEffectsLock)
			{
				EnsureUserEffectsLoaded();
				return _userEffects.ToArray();
			}
		}
	}

	internal string? CustomEffectsError
	{
		get
		{
			EnsureUserEffectsLoaded();
			return _userEffectsError;
		}
	}

	internal string? CustomModeId => _customModeId;

	/// <summary>当前选中的自定义效果模式号（500+槽位）；未选中或 ID 丢失返回 -1。</summary>
	internal int CustomMode => CustomModeFor(_customModeId);

	/// <summary>丢掉已加载的自定义效果表，下次访问重新读盘。</summary>
	internal void ReloadUserEffects()
	{
		lock (_userEffectsLock)
		{
			_userEffectsLoaded = false;
			_userEffects.Clear();
			_userEffectsError = null;
		}
	}

	private void EnsureUserEffectsLoaded()
	{
		lock (_userEffectsLock)
		{
			if (_userEffectsLoaded) return;
			_userEffectsLoaded = true;
			UserEffectStore.LoadResult result = UserEffectStore.Load(CustomEffectsPath);
			_userEffects.Clear();
			_userEffects.AddRange(result.Effects);
			_userEffectsError = result.Error.Length > 0 ? result.Error : null;
			if (result.Error.Length > 0)
			{
				Logger.WriteLineIfChanged("custom-effects-load", "[custom-fx] 自定义效果加载：" + result.Path + " · " + result.Error);
			}
		}
	}

	internal int CustomModeFor(Guid id)
	{
		if (id == Guid.Empty) return -1;
		lock (_userEffectsLock)
		{
			EnsureUserEffectsLoaded();
			int count = Math.Min(_userEffects.Count, CustomModeSlots);
			for (int i = 0; i < count; i++)
			{
				if (_userEffects[i].Id == id) return CustomModeBase + i;
			}
			return -1;
		}
	}

	internal int CustomModeFor(string? idText)
	{
		if (string.IsNullOrWhiteSpace(idText)) return -1;
		return Guid.TryParse(idText.Trim(), out Guid id) ? CustomModeFor(id) : -1;
	}

	internal UserEffect? UserEffectForMode(int mode)
	{
		if (!IsCustomMode(mode)) return null;
		lock (_userEffectsLock)
		{
			EnsureUserEffectsLoaded();
			int index = mode - CustomModeBase;
			return index < _userEffects.Count ? _userEffects[index] : null;
		}
	}

	/// <summary>深拷贝一份自定义效果，编辑/预览只替换列表元素、不改正在渲染的实例。</summary>
	internal static UserEffect CloneUserEffect(UserEffect source)
	{
		return new UserEffect
		{
			Id = source.Id,
			Name = source.Name ?? "",
			Version = source.Version,
			Fps = source.Fps,
			Layers = (source.Layers ?? new List<UserLayer>()).Select(layer => new UserLayer
			{
				SourceMode = layer.SourceMode,
				Style = layer.Style ?? "",
				Enabled = layer.Enabled,
				Opacity = layer.Opacity,
				MixMode = layer.MixMode,
				ColorMode = layer.ColorMode,
				Colors = layer.Colors == null ? Array.Empty<string>() : (string[])layer.Colors.Clone(),
				Speed = layer.Speed,
				Direction = layer.Direction,
				Angle = layer.Angle,
				Params = layer.Params == null
					? new Dictionary<string, int>(StringComparer.Ordinal)
					: new Dictionary<string, int>(layer.Params, StringComparer.Ordinal)
			}).ToList()
		};
	}

	/// <summary>保存（新增或更新）自定义效果到 custom-effects.json；校验失败/写盘失败不改动内存表。</summary>
	internal bool SaveUserEffect(UserEffect effect, out string error)
	{
		error = "";
		if (effect == null)
		{
			error = "自定义效果为空";
			return false;
		}
		UserEffect copy = CloneUserEffect(effect);
		if (copy.Id == Guid.Empty) copy.Id = Guid.NewGuid();
		if (!UserEffectRules.Normalize(copy))
		{
			error = "自定义效果无效（至少需要 1 个有效层）";
			return false;
		}
		lock (_userEffectsLock)
		{
			EnsureUserEffectsLoaded();
			int index = _userEffects.FindIndex(item => item.Id == copy.Id);
			var backup = _userEffects.ToList();
			if (index >= 0)
			{
				_userEffects[index] = copy;
			}
			else if (_userEffects.Count < CustomModeSlots)
			{
				_userEffects.Add(copy);
			}
			else
			{
				error = "自定义效果数量已达上限（" + CustomModeSlots + " 个）";
				return false;
			}
			if (!UserEffectStore.Save(CustomEffectsPath, _userEffects, out error))
			{
				_userEffects.Clear();
				_userEffects.AddRange(backup);
				return false;
			}
			_userEffectsError = null;
			return true;
		}
	}

	/// <summary>从 custom-effects.json 删除自定义效果；若删除的是当前选中/正在播放的槽位，回落静态。</summary>
	internal bool DeleteUserEffect(Guid id, out string error)
	{
		error = "";
		lock (_userEffectsLock)
		{
			EnsureUserEffectsLoaded();
			int index = _userEffects.FindIndex(item => item.Id == id);
			if (index < 0)
			{
				error = "自定义效果不存在";
				return false;
			}
			var backup = _userEffects.ToList();
			_userEffects.RemoveAt(index);
			if (!UserEffectStore.Save(CustomEffectsPath, _userEffects, out error))
			{
				_userEffects.Clear();
				_userEffects.AddRange(backup);
				return false;
			}
			_userEffectsError = null;
			if (_customModeId != null && Guid.TryParse(_customModeId, out Guid selected) && selected == id)
			{
				_customModeId = null;
			}
			int removedSlot = CustomModeBase + index;
			if (KbHidMode == removedSlot) KbHidMode = ModeStatic;
			if (_lastSavedMode == removedSlot) _lastSavedMode = ModeStatic;
			if (IsCustomMode(KbHidMode) && UserEffectForMode(KbHidMode) == null) KbHidMode = ModeStatic;
			return true;
		}
	}

	/// <summary>
	/// 预览用：把效果写入内存表（新效果追加到末尾，不改写 custom-effects.json），返回槽位模式号。
	/// 调用方随后 ApplyMode(返回的模式, reload: true) 即可实时看到合成结果；关闭编辑器时 ReloadUserEffects 丢弃。
	/// </summary>
	internal int PreviewUserEffect(UserEffect effect, out string error)
	{
		error = "";
		if (effect == null)
		{
			error = "自定义效果为空";
			return -1;
		}
		UserEffect copy = CloneUserEffect(effect);
		if (copy.Id == Guid.Empty) copy.Id = Guid.NewGuid();
		if (!UserEffectRules.Normalize(copy))
		{
			error = "自定义效果无效（至少需要 1 个有效层）";
			return -1;
		}
		lock (_userEffectsLock)
		{
			EnsureUserEffectsLoaded();
			int index = _userEffects.FindIndex(item => item.Id == copy.Id);
			if (index < 0)
			{
				if (_userEffects.Count >= CustomModeSlots)
				{
					error = "自定义效果数量已达上限（" + CustomModeSlots + " 个）";
					return -1;
				}
				_userEffects.Add(copy);
				index = _userEffects.Count - 1;
			}
			else
			{
				_userEffects[index] = copy;
			}
			return CustomModeBase + index;
		}
	}

	/// <summary>选中自定义效果（只改内存中的 customMode ID，由调用方 SaveConfig 落盘）。</summary>
	internal void SelectUserEffect(Guid id)
	{
		if (CustomModeFor(id) < 0) return;
		_customModeId = id.ToString();
	}

	internal void SelectUserEffectMode(int mode)
	{
		UserEffect? effect = UserEffectForMode(mode);
		if (effect != null) _customModeId = effect.Id.ToString();
	}

	/// <summary>加载阶段的自定义模式回落：ID 丢失/JSON 损坏/版本不符 → 静态(9)，只改内存不回写 rgb.cfg。</summary>
	private void SanitizeCustomConfig()
	{
		bool referenced = _customModeId != null || IsCustomMode(KbHidMode) || IsCustomMode(_lastSavedMode);
		if (!referenced) return;
		EnsureUserEffectsLoaded();
		int idSlot = CustomModeFor(_customModeId);
		if (_customModeId != null && idSlot < 0)
		{
			Logger.WriteLine("[custom-fx] customMode=" + _customModeId + " 没有对应的自定义效果，回落静态");
			_customModeId = null;
		}
		else if (idSlot >= 0)
		{
			_customModeId = _userEffects[idSlot - CustomModeBase].Id.ToString();
		}
		if (IsCustomMode(KbHidMode))
		{
			int requested = KbHidMode;
			UserEffect? slotEffect = UserEffectForMode(requested);
			if (slotEffect == null)
			{
				if (idSlot >= 0)
				{
					KbHidMode = idSlot;
				}
				else
				{
					Logger.WriteLine("[custom-fx] 自定义模式 " + requested + " 不可用，回落静态");
					KbHidMode = ModeStatic;
				}
			}
			else if (idSlot >= 0 && idSlot != requested)
			{
				// customMode 的 ID 是显式选择，优先于旧的槽位号。
				KbHidMode = idSlot;
			}
			else if (idSlot < 0)
			{
				_customModeId = slotEffect.Id.ToString();
				idSlot = requested;
			}
		}
		if (IsCustomMode(_lastSavedMode) && UserEffectForMode(_lastSavedMode) == null)
		{
			Logger.WriteLine("[custom-fx] 上次模式 " + _lastSavedMode + " 不可用，回落静态");
			_lastSavedMode = ModeStatic;
		}
	}

	/// <summary>
	/// 自定义效果渲染：每个启用的层用独立 KeyboardRgb 引擎渲染到自己的 512B 缓冲，
	/// 合成线程按效果帧率读最新层帧并混合后只下发最终帧。
	/// <para>层引擎随效果启动创建、随停效/切模式销毁，状态型渲染器的状态由此一次性初始化并清空。</para>
	/// </summary>
	private void EffectUserCustom(int mode, int generation)
	{
		UserEffect? effect = UserEffectForMode(mode);
		if (effect == null) return;
		int fps = UserEffectRules.NormalizeFps(effect.Fps);
		var engines = new List<UserLayerEngine>(UserEffect.MaxLayers);
		try
		{
			foreach (UserLayer layer in effect.Layers)
			{
				if (!layer.Enabled || !UserEffectRules.IsLocalSourceMode(layer.SourceMode)) continue;
				var engine = new KeyboardRgb
				{
					IsLayerEngine = true,
					TargetFps = fps,
					_inputHost = this
				};
				UserEffectLayerBinder.Apply(engine, layer);
				var wrapper = new UserLayerEngine(layer, engine);
				wrapper.Start();
				engines.Add(wrapper);
			}

			var compositor = new UserEffectCompositor();
			int lastBrightness = -1;
			bool hasPrev = false;
			bool sentAny = false;
			var waitClock = Stopwatch.StartNew();
			while (!_stop && generation == _generation && Volatile.Read(ref _pendingMode) < 0)
			{
				compositor.Begin();
				bool allReady = true;
				for (int i = 0; i < engines.Count; i++)
				{
					UserLayerEngine layerEngine = engines[i];
					if (!layerEngine.ReadFrame(compositor.LayerScratch))
					{
						allReady = false;
						continue;
					}
					compositor.ApplyLayer(compositor.LayerScratch, layerEngine.Layer.Opacity, layerEngine.Layer.MixMode);
				}
				// 首帧前等各层都产出第一帧（最多 500ms），避免把半成品帧刷到键盘上。
				if (!allReady && !sentAny && waitClock.ElapsedMilliseconds < 500)
				{
					Thread.Sleep(2);
					continue;
				}
				int brightness = Brightness;
				bool brightnessChanged = brightness != lastBrightness;
				if (brightnessChanged || !hasPrev || compositor.Changed())
				{
					SendFrame(compositor.Accumulated, generation, brightness);
					compositor.Commit();
					lastBrightness = brightness;
					hasPrev = true;
					sentAny = true;
				}
				PaceFrame(fps);
			}
		}
		finally
		{
			foreach (UserLayerEngine layerEngine in engines)
			{
				layerEngine.Stop();
			}
		}
	}

	/// <summary>单层渲染引擎：子 KeyboardRgb 实例的帧被捕获进独立 512B 缓冲，不直接下发。</summary>
	private sealed class UserLayerEngine
	{
		private readonly object _gate = new();
		private readonly byte[] _frame = new byte[BufSize];
		private bool _hasFrame;

		internal UserLayer Layer { get; }
		internal KeyboardRgb Engine { get; }

		internal UserLayerEngine(UserLayer layer, KeyboardRgb engine)
		{
			Layer = layer;
			Engine = engine;
			engine.FrameCapture = Capture;
		}

		internal bool ReadFrame(Span<byte> destination)
		{
			lock (_gate)
			{
				if (!_hasFrame) return false;
				_frame.AsSpan().CopyTo(destination);
				return true;
			}
		}

		internal void Start() => Engine.ApplyMode(Layer.SourceMode);

		internal void Stop()
		{
			Engine.FrameCapture = null;
			Engine.StopEffectInternal(turnOff: false);
		}

		private void Capture(byte[] buffer, int generation)
		{
			lock (_gate)
			{
				Buffer.BlockCopy(buffer, 0, _frame, 0, BufSize);
				_hasFrame = true;
			}
		}
	}
}
