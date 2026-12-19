using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MROToolkit.Display;

/// <summary>自定义校色 ICC：直接经 Windows 颜色管理（WCS）关联/解除，不经由 GCU。</summary>
public static class IccHelper
{
	private const uint WCS_PROFILE_MANAGEMENT_SCOPE_CURRENT_USER = 1;
	private const string IcmRoot = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM";
	private const string SpoolColorDir = @"C:\Windows\System32\spool\drivers\color";
	private static readonly string UserColorDir = Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
		@"Microsoft\Windows\Color");

	[DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool WcsAssociateColorProfileWithDevice(uint scope, string profileName, string deviceName);

	[DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool WcsDisassociateColorProfileFromDevice(uint scope, string profileName, string deviceName);

	/// <summary>云端官方 ICC 目录。</summary>
	public static string OfficialIccDir => Path.Combine(
		SettingsBackup.RoamingDirectory, "ICC");

	/// <summary>用户自定义 ICC 目录。</summary>
	public static string CustomIccDir => Path.Combine(
		SettingsBackup.RoamingDirectory, "customICC");

	/// <summary>旧版本放在程序根目录的 customICC（只用于一次性迁移）。</summary>
	private static string LegacyCustomIccDir => Path.Combine(AppContext.BaseDirectory, "customICC");

	public static void EnsureCustomIccDir()
	{
		try
		{
			Directory.CreateDirectory(OfficialIccDir);
			Directory.CreateDirectory(CustomIccDir);
			MigrateLegacyCustomIccOnce();
			ImportBundledIccFromProgramDir();
		}
		catch
		{
		}
	}

	/// <summary>程序目录或程序目录\ICC 下自带的 ICC，首次发现时复制到用户 customICC。</summary>
	private static void ImportBundledIccFromProgramDir()
	{
		try
		{
			string[] dirs =
			{
				AppContext.BaseDirectory,
				Path.Combine(AppContext.BaseDirectory, "ICC"),
				Path.Combine(AppContext.BaseDirectory, "customICC")
			};
			foreach (string dir in dirs)
			{
				if (!Directory.Exists(dir))
				{
					continue;
				}
				foreach (string file in Directory.EnumerateFiles(dir, "*.icm").Concat(Directory.EnumerateFiles(dir, "*.icc")))
				{
					string name = Path.GetFileName(file);
					string dest = Path.Combine(CustomIccDir, name);
					if (File.Exists(dest))
					{
						continue;
					}
					try
					{
						File.Copy(file, dest, overwrite: false);
						Logger.WriteLine("已导入程序目录 ICC: " + name);
					}
					catch
					{
					}
				}
			}
		}
		catch
		{
		}
	}
	/// <summary>旧版 customICC（程序目录）里的文件迁移到用户数据目录；只做一次，失败不影响启动。</summary>
	private static void MigrateLegacyCustomIccOnce()
	{
		try
		{
			string legacy = LegacyCustomIccDir;
			if (!Directory.Exists(legacy) || string.Equals(legacy.TrimEnd('\\'), CustomIccDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
			{
				return;
			}
			if (Directory.EnumerateFiles(CustomIccDir, "*.ic*").FirstOrDefault() != null || Directory.EnumerateFiles(legacy, "*.ic*").FirstOrDefault() == null)
			{
				return;
			}
			foreach (string file in Directory.EnumerateFiles(legacy))
			{
				string dest = Path.Combine(CustomIccDir, Path.GetFileName(file));
				if (!File.Exists(dest))
				{
					File.Copy(file, dest, overwrite: false);
				}
			}
		}
		catch
		{
		}
	}


	/// <summary>列出 customICC 目录下的全部 .icc/.icm 文件名（排序）。</summary>
	/// <summary>多文件 ICC 包里的默认校色文件名；单文件包没有这个文件。</summary>
	public const string DefaultIccFileName = "default.icc";

	public static bool IsDefaultIccName(string? fileName)
	{
		string name = Path.GetFileName(fileName ?? "");
		return string.Equals(name, "default.icc", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(name, "default.icm", StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>多文件 ICC 包按标准名显示；未知文件保留文件名。</summary>
	public static string DisplayNameFor(string? fileName)
	{
		string name = Path.GetFileName(fileName ?? "");
		if (IsDefaultIccName(name)) return "默认校色";
		string stem = Path.GetFileNameWithoutExtension(name);
		return stem.ToLowerInvariant() switch
		{
			"srgb" => "sRGB",
			"displayp3" or "p3" or "dcip3" => "P3",
			"adobergb" => "AdobeRGB",
			_ => name
		};
	}

	/// <summary>标准校色文件 → 原生档位：2=sRGB、3=P3、4=AdobeRGB。</summary>
	public static int StandardLevelFor(string? fileName)
	{
		string name = Path.GetFileName(fileName ?? "");
		if (IsDefaultIccName(name)) return 1;
		string stem = Path.GetFileNameWithoutExtension(name);
		return stem.ToLowerInvariant() switch
		{
			"srgb" => 2,
			"displayp3" or "p3" or "dcip3" => 3,
			"adobergb" => 4,
			_ => 0
		};
	}

	public static string? FindStandardIcc(int mode)
	{
		foreach (string file in ListOfficialIccFiles())
		{
			if (StandardLevelFor(file) == mode)
			{
				return file;
			}
		}
		return null;
	}

	public static int HighestStandardLevel()
	{
		int level = 1;
		foreach (string file in ListOfficialIccFiles())
		{
			level = Math.Max(level, StandardLevelFor(file));
		}
		return level;
	}

	public static IReadOnlyList<string> FactoryIccFiles()
	{
		string raw = AppConfig.GetString("calib_factory_files") ?? "";
		if (!string.IsNullOrWhiteSpace(raw))
		{
			return raw.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		}
		string one = AppConfig.GetString("calib_factory_icc") ?? "";
		if (!string.IsNullOrWhiteSpace(one)) return new[] { one };
		return ListOfficialIccFiles();
	}

	/// <summary>当前应作为“默认校色”的 ICC：优先云端 factory，其次单文件包唯一文件，最后 Default.icm。</summary>
	public static string ResolveDefaultIccFile()
	{
		string configured = AppConfig.GetString("calib_factory_icc") ?? "";
		if (!string.IsNullOrWhiteSpace(configured)) return configured;
		List<string> files = ListOfficialIccFiles();
		if (files.Count == 1) return files[0];
		return files.FirstOrDefault(IsDefaultIccName) ?? "";
	}

	/// <summary>只对“云端获取”的来源补登记官方默认；用户导入的 ICC 不能被误当成出厂校色。</summary>
	public static string EnsureFactoryIccBound()
	{
		string configured = AppConfig.GetString("calib_factory_icc") ?? "";
		List<string> files = ListOfficialIccFiles();
		if (!string.IsNullOrWhiteSpace(configured)
			&& File.Exists(Path.Combine(OfficialIccDir, Path.GetFileName(configured))))
		{
			return configured;
		}
		// 配置指向的文件被删掉了（用户手动清理过目录）：按磁盘上真实存在的文件重绑，
		// 否则注册表里的关联会一直挂在一个已经不存在的文件上。
		if (!string.IsNullOrWhiteSpace(configured))
		{
			Logger.WriteLine("[calib] 默认校色文件已不存在，重新绑定：" + configured);
		}
		if (files.Count == 0)
		{
			AppConfig.Remove("calib_factory_icc");
			AppConfig.Remove("calib_factory_files");
			AppConfig.Flush();
			return "";
		}
		string candidate = files.FirstOrDefault(IsDefaultIccName) ?? files[0];
		AppConfig.Set("calib_factory_icc", candidate);
		AppConfig.Set("calib_factory_files", string.Join("|", files));
		AppConfig.Set("calib_icc_origin", "cloud");
		AppConfig.Flush();
		return candidate;
	}

	public static bool HasFactoryIccFile()
	{
		foreach (string file in FactoryIccFiles())
		{
			if (File.Exists(Path.Combine(OfficialIccDir, Path.GetFileName(file))))
			{
				return true;
			}
		}
		return false;
	}

	public static bool IsFactoryIcc(string? fileName)
	{
		string name = Path.GetFileName(fileName ?? "");
		foreach (string factory in FactoryIccFiles())
		{
			if (string.Equals(Path.GetFileName(factory), name, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	public static List<string> ListOfficialIccFiles()
	{
		EnsureCustomIccDir();
		return EnumerateIccFiles(OfficialIccDir);
	}

	public static List<string> ListCustomIccFiles()
	{
		EnsureCustomIccDir();
		return EnumerateIccFiles(CustomIccDir);
	}

	private static List<string> EnumerateIccFiles(string dir)
	{
		List<string> list = new List<string>();
		try
		{
			foreach (string file in Directory.EnumerateFiles(dir, "*.icc"))
			{
				list.Add(Path.GetFileName(file));
			}
			foreach (string file in Directory.EnumerateFiles(dir, "*.icm"))
			{
				list.Add(Path.GetFileName(file));
			}
		}
		catch
		{
		}
		list.Sort(StringComparer.OrdinalIgnoreCase);
		return list;
	}

	/// <summary>导入 ICC 到 customICC 目录，返回落地后的文件名；同名自动加序号。</summary>
	public static string? ImportIcc(string sourcePath)
	{
		EnsureCustomIccDir();
		string fileName = Path.GetFileName(sourcePath);
		string dest = Path.Combine(CustomIccDir, fileName);
		try
		{
			if (string.Equals(sourcePath, dest, StringComparison.OrdinalIgnoreCase))
			{
				return fileName;
			}
			if (File.Exists(dest))
			{
				string stem = Path.GetFileNameWithoutExtension(fileName);
				string ext = Path.GetExtension(fileName);
				bool placed = false;
				for (int i = 1; i < 1000; i++)
				{
					string candidate = Path.Combine(CustomIccDir, stem + " (" + i + ")" + ext);
					if (!File.Exists(candidate))
					{
						dest = candidate;
						placed = true;
						break;
					}
				}
				if (!placed)
				{
					return null;
				}
			}
			File.Copy(sourcePath, dest, overwrite: false);
			return Path.GetFileName(dest);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("ICC 导入失败: " + ex.Message);
			return null;
		}
	}

	/// <summary>删除 customICC/ICC 目录中的一个配置文件；如果它是当前应用项，先解除关联。</summary>
	public static string? ImportOfficialIcc(string sourcePath)
	{
		EnsureCustomIccDir();
		string name = Path.GetFileName(sourcePath);
		if (string.IsNullOrWhiteSpace(name)) return null;
		string dest = Path.Combine(OfficialIccDir, name);
		try
		{
			if (string.Equals(sourcePath, dest, StringComparison.OrdinalIgnoreCase))
			{
				return name;
			}
			File.Copy(sourcePath, dest, overwrite: true);
			return name;
		}
		catch
		{
			return null;
		}
	}

	/// <summary>手动云端获取成功后，用新包覆盖官方目录：删除不在新包里的旧文件。</summary>
	public static void ReplaceOfficialIccSet(IEnumerable<string> fileNames)
	{
		try
		{
			HashSet<string> keep = new(fileNames.Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
			EnsureCustomIccDir();
			foreach (string file in Directory.EnumerateFiles(OfficialIccDir, "*.ic*"))
			{
				if (!keep.Contains(Path.GetFileName(file)))
				{
					File.Delete(file);
				}
			}
		}
		catch
		{
		}
	}

	public static bool DeleteIcc(string fileName)
	{
		try
		{
			if (string.IsNullOrWhiteSpace(fileName)
				|| !string.Equals(fileName, Path.GetFileName(fileName), StringComparison.Ordinal))
			{
				return false;
			}
			EnsureCustomIccDir();
			string path = Path.Combine(CustomIccDir, fileName);
			if (!File.Exists(path))
			{
				return false;
			}
            bool selected = string.Equals(AppConfig.GetString("calib_custom_icc"), fileName, StringComparison.OrdinalIgnoreCase);
            bool active = selected && AppConfig.Get("calib_mode") == 999 && AppConfig.Is("calib_enabled");
            string? replacement = ListCustomIccFiles().FirstOrDefault(file =>
                !IsFactoryIcc(file) && !string.Equals(file, fileName, StringComparison.OrdinalIgnoreCase));
            if (active && replacement != null && !ApplyIcc(Path.Combine(CustomIccDir, replacement)))
                return false;
            if (active && replacement == null)
                ClearAllIcc();
            File.Delete(path);
            if (selected)
            {
                if (replacement != null)
                    AppConfig.Set("calib_custom_icc", replacement);
                else
                {
                    AppConfig.Remove("calib_custom_icc");
                    if (AppConfig.Get("calib_mode") == 999)
                    {
                        AppConfig.Set("calib_mode", 1);
                        AppConfig.Set("calib_enabled", 0);
                    }
                }
                AppConfig.Flush();
            }
			Logger.WriteLine("自定义 ICC 已删除: " + fileName);
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("删除自定义 ICC 失败: " + ex.Message);
			return false;
		}
	}

	/// <summary>把指定 ICC 文件关联到笔记本内屏（不走 GCU）。</summary>
	public static bool ApplyIcc(string profilePath)
	{
		try
		{
			return ApplyIccCore(profilePath);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("ICC 应用异常: " + ex.Message);
			return false;
		}
	}

	private static readonly object ProfileLock = new();

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool InstallColorProfileW(string? machine, string path);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool WcsSetDefaultColorProfile(uint scope, string device, int type, int subtype, uint id, string profile);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool WcsGetDefaultColorProfile(uint scope, string device, int type, int subtype, uint id, uint bytes, System.Text.StringBuilder profile);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool WcsSetUsePerUserProfiles(string device, uint deviceClass, bool enabled);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool WcsGetUsePerUserProfiles(string device, uint deviceClass, out bool enabled);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string display, uint index, ref MonitorInfo monitor, uint flags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    private const uint DisplayClass = 0x6D6E7472;
    private const int IccType = 0;
    private const int StandardSubtype = 4;

    private static string? MonitorName()
    {
        string? display = ScreenNative.FindLaptopScreen(log: true);
        if (string.IsNullOrEmpty(display)) return null;
        string? name = null;
        MonitorInfo monitor = new() { Size = Marshal.SizeOf<MonitorInfo>() };
        for (uint index = 0; EnumDisplayDevices(display, index, ref monitor, 0); index++)
        {
            if ((monitor.Flags & 1) == 0) continue;
            if (name != null) return null;
            name = monitor.Name;
        }
        return name;
    }

    private static string? DefaultProfile(string device)
    {
        var buffer = new System.Text.StringBuilder(1024);
        return WcsGetDefaultColorProfile(WCS_PROFILE_MANAGEMENT_SCOPE_CURRENT_USER, device, IccType, StandardSubtype, 0, 2048, buffer)
            ? Path.GetFileName(buffer.ToString()) : null;
    }

    private static bool SetProfile(string device, string name) =>
        WcsSetDefaultColorProfile(WCS_PROFILE_MANAGEMENT_SCOPE_CURRENT_USER, device, IccType, StandardSubtype, 0, name)
        && string.Equals(DefaultProfile(device), name, StringComparison.OrdinalIgnoreCase);

    private static bool ApplyIccCore(string profilePath)
    {
        lock (ProfileLock)
        {
            string? device = MonitorName();
            if (string.IsNullOrEmpty(device) || !File.Exists(profilePath)) return false;
            string name = Path.GetFileName(profilePath);
            string installed = Path.Combine(SpoolColorDir, name);
            if (File.Exists(installed) && !File.ReadAllBytes(installed).SequenceEqual(File.ReadAllBytes(profilePath)))
            {
                Logger.WriteLine("ICC 同名配置内容冲突，请重命名后导入：" + name);
                return false;
            }
            if (!File.Exists(installed) && !InstallColorProfileW(null, profilePath)) return false;
            if (!WcsGetUsePerUserProfiles(device, DisplayClass, out bool perUser)) return false;
            string? previous = DefaultProfile(device);
            string? owned = AppConfig.GetString("calib_wcs_active");
            bool continuing = owned != null && device == AppConfig.GetString("calib_wcs_device")
                && string.Equals(previous, owned, StringComparison.OrdinalIgnoreCase) && perUser;
            if (!perUser && !WcsSetUsePerUserProfiles(device, DisplayClass, true)) return false;
            bool alreadyDefault = string.Equals(previous, name, StringComparison.OrdinalIgnoreCase);
            bool associated = !alreadyDefault && WcsAssociateColorProfileWithDevice(1, name, device);
            if (!SetProfile(device, name))
            {
                Logger.WriteLine("ICC 默认配置未确认：" + name + " Win32=" + Marshal.GetLastWin32Error());
                if (associated) WcsDisassociateColorProfileFromDevice(1, name, device);
                if (!string.IsNullOrEmpty(previous)) SetProfile(device, previous);
                if (!perUser) WcsSetUsePerUserProfiles(device, DisplayClass, false);
                return false;
            }
            if (!continuing)
            {
                AppConfig.Set("calib_wcs_previous", previous ?? "");
                AppConfig.Set("calib_wcs_per_user", perUser ? 1 : 0);
            }
            AppConfig.Set("calib_wcs_device", device);
            AppConfig.Set("calib_wcs_active", name);
            AppConfig.Set("calib_applied_icc", name);
            AppConfig.Flush();
            Logger.WriteLine("ICC 默认配置已确认：" + device + " " + name);
            return true;
        }
    }

    public static void ClearAllIcc()
    {
        try
        {
            lock (ProfileLock)
            {
                string? device = MonitorName();
                string? active = AppConfig.GetString("calib_wcs_active");
                string? name = active ?? AppConfig.GetString("calib_applied_icc");
                if (string.IsNullOrEmpty(device) || string.IsNullOrEmpty(name)) return;
                if (active != null && device != AppConfig.GetString("calib_wcs_device")) return;
                if (string.Equals(DefaultProfile(device), name, StringComparison.OrdinalIgnoreCase))
                {
                    string? previous = AppConfig.GetString("calib_wcs_previous");
                    if (active != null && !string.IsNullOrEmpty(previous))
                    {
                        if (!SetProfile(device, previous)) return;
                    }
                    else if (!WcsDisassociateColorProfileFromDevice(1, name, device)) return;
                    if (active != null && !AppConfig.Is("calib_wcs_per_user")
                        && !WcsSetUsePerUserProfiles(device, DisplayClass, false)) return;
                }
                AppConfig.Remove("calib_wcs_active");
                AppConfig.Remove("calib_applied_icc");
                AppConfig.Flush();
            }
        }
        catch (Exception ex) { Logger.WriteLine("取消 ICC 关联异常: " + ex.Message); }
    }
}