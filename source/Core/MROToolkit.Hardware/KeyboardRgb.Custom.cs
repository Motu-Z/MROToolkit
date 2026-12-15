using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using MROToolkit.Helpers;

namespace MROToolkit.Hardware;

/// <summary>用户自定义效果（本地自定义模式 500–519）：层引擎 + 合成循环 + customMode 解析。</summary>
public partial class KeyboardRgb
{
	internal const int CustomModeBase = 500;
	internal const int CustomModeSlots = 20;

	private readonly List<UserEffect> _userEffects = new();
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
			EnsureUserEffectsLoaded();
			return _userEffects;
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
		_userEffectsLoaded = false;
		_userEffects.Clear();
		_userEffectsError = null;
	}

	private void EnsureUserEffectsLoaded()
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

	internal int CustomModeFor(Guid id)
	{
		if (id == Guid.Empty) return -1;
		EnsureUserEffectsLoaded();
		int count = Math.Min(_userEffects.Count, CustomModeSlots);
		for (int i = 0; i < count; i++)
		{
			if (_userEffects[i].Id == id) return CustomModeBase + i;
		}
		return -1;
	}

	internal int CustomModeFor(string? idText)
	{
		if (string.IsNullOrWhiteSpace(idText)) return -1;
		return Guid.TryParse(idText.Trim(), out Guid id) ? CustomModeFor(id) : -1;
	}

	internal UserEffect? UserEffectForMode(int mode)
	{
		if (!IsCustomMode(mode)) return null;
		EnsureUserEffectsLoaded();
		int index = mode - CustomModeBase;
		return index < _userEffects.Count ? _userEffects[index] : null;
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

		internal void Start() => Engine.StartMode(Layer.SourceMode);

		internal void Stop()
		{
			Engine.FrameCapture = null;
			Engine.StopEffectInternal(sendOffFrame: false);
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
