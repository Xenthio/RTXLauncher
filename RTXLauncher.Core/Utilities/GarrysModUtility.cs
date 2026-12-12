// Services/GarrysModUtility.cs
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace RTXLauncher.Core.Utilities;

public static class GarrysModUtility
{
	/// <summary>
	/// When enabled, use the launcher executable directory as the install root.
	/// </summary>
	public static bool UseLocalInstallPath { get; set; } = false;

	/// <summary>
	/// Optional user-selected installation root for the RTX game copy.
	/// </summary>
	public static string ManuallySpecifiedInstallPath { get; set; } = string.Empty;

	/// <summary>
	/// Gets the preferred Garry's Mod RTX installation folder.
	/// An explicit user-selected location takes precedence. Otherwise, developers
	/// can opt back into the historical "next to the launcher" behavior, and the
	/// default remains a per-user app data directory.
	/// </summary>
	public static string GetThisInstallFolder()
	{
		if (!string.IsNullOrWhiteSpace(ManuallySpecifiedInstallPath))
		{
			return Path.GetFullPath(ManuallySpecifiedInstallPath);
		}

		if (UseLocalInstallPath)
		{
			return GetLauncherDirectory();
		}

		return GetDefaultInstallFolder();
	}

	public static string GetDefaultInstallFolder()
	{
		return Path.Combine(
			Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
			"RTXLauncher",
			"Game");
	}

	/// <summary>
	/// Detects whether a path points to a OneDrive-managed folder on Windows.
	/// </summary>
	public static bool IsPathUnderOneDrive(string? path, out string? oneDriveRoot)
	{
		oneDriveRoot = null;

		if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path))
		{
			return false;
		}

		string normalizedPath;
		try
		{
			normalizedPath = NormalizePath(path);
		}
		catch
		{
			return false;
		}

		foreach (var candidateRoot in GetOneDriveRoots())
		{
			if (PathsEqual(normalizedPath, candidateRoot) || IsChildPathOf(normalizedPath, candidateRoot))
			{
				oneDriveRoot = candidateRoot;
				return true;
			}
		}

		return false;
	}

	private static string GetLauncherDirectory()
	{
		string? exePath = Process.GetCurrentProcess().MainModule?.FileName;
		return Path.GetDirectoryName(exePath) ?? "N/A";
	}

	/// <summary>
	/// Finds the vanilla Garry's Mod installation folder using Steam libraries.
	/// </summary>
	/// <param name="manualPath">An optional, user-specified path to check first.</param>
	public static string? GetVanillaInstallFolder(string? manualPath = null)
	{
		return SteamLibraryUtility.GetGameInstallFolder("GarrysMod", manualPath);
	}

	/// <summary>
	/// Determines the type of Garry's Mod installation at a given path by reading Steam's ACF manifest.
	/// Falls back to file-based detection if ACF cannot be read.
	/// </summary>
	/// <param name="path">The root directory of the installation to check.</param>
	/// <returns>A string identifier like "gmod_x86-64", "gmod_i386", "gmod_main", or "unknown".</returns>
	public static string GetInstallType(string? path)
	{
		if (string.IsNullOrEmpty(path)) return "unknown";

		if (!Directory.Exists(Path.Combine(path, "garrysmod")))
		{
			return "unknown";
		}

		// The 64-bit binaries, on whichever branch: the main branch now ships
		// them beside its 32-bit ones (gmod_win64.exe), as the x86-64 branch
		// does (bin/win64/gmod.exe).
		if (Has64BitBinaries(path)) return "gmod_x86-64";

		// Try to detect from Steam ACF manifest first
		var acfType = GetInstallTypeFromSteamAcf(path);
		if (acfType != null)
		{
			return acfType;
		}

		// Fallback to file-based detection
		if (File.Exists(Path.Combine(path, "bin", "win64", "gmod.exe"))) return "gmod_x86-64";
		if (File.Exists(Path.Combine(path, "bin", "gmod.exe"))) return "gmod_i386";
		if (File.Exists(Path.Combine(path, "gmod.exe"))) return "gmod_main";
		if (File.Exists(Path.Combine(path, "hl2.exe"))) return "gmod_main-legacy";
		return "gmod_unknown";
	}

	/// <summary>
	/// Whether an installation has Garry's Mod's 64-bit binaries: a 64-bit game
	/// executable (gmod_win64.exe on the main branch, bin/win64/gmod.exe on the
	/// x86-64 branch) and the 64-bit shader API that OpenRemix's proxy wraps.
	/// </summary>
	public static bool Has64BitBinaries(string? path)
	{
		if (string.IsNullOrEmpty(path)) return false;
		var win64 = Path.Combine(path, "bin", "win64");
		if (!File.Exists(Path.Combine(win64, "shaderapidx9.dll")) &&
			!File.Exists(Path.Combine(win64, "shaderapidx9_orig.dll")))
			return false;
		return File.Exists(Path.Combine(path, "gmod_win64.exe")) || File.Exists(Path.Combine(win64, "gmod.exe"));
	}

	/// <summary>
	/// Gives an installation the 64-bit binaries of a Garry's Mod installation
	/// that has them, where it has none: one made from the main branch before
	/// that shipped the 64-bit game (it has the 32-bit files only). Copies
	/// gmod_win64.exe and the files of bin/win64 that the installation lacks;
	/// nothing it has is replaced.
	/// </summary>
	/// <returns>Whether the installation has the 64-bit binaries now.</returns>
	public static bool Add64BitBinaries(string? vanillaPath, string installPath)
	{
		if (Has64BitBinaries(installPath)) return true;
		if (string.IsNullOrEmpty(vanillaPath) || !Has64BitBinaries(vanillaPath)) return false;
		if (string.Equals(Path.GetFullPath(vanillaPath).TrimEnd('\\', '/'), Path.GetFullPath(installPath).TrimEnd('\\', '/'),
			StringComparison.OrdinalIgnoreCase)) return false;

		var source = Path.Combine(vanillaPath, "bin", "win64");
		foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
		{
			var target = Path.Combine(installPath, "bin", "win64", Path.GetRelativePath(source, file));
			if (File.Exists(target)) continue;
			Directory.CreateDirectory(Path.GetDirectoryName(target)!);
			File.Copy(file, target);
		}
		var executable = Path.Combine(vanillaPath, "gmod_win64.exe");
		if (File.Exists(executable) && !File.Exists(Path.Combine(installPath, "gmod_win64.exe")))
		{
			File.Copy(executable, Path.Combine(installPath, "gmod_win64.exe"));
		}
		return Has64BitBinaries(installPath);
	}

	/// <summary>
	/// Reads the Steam ACF manifest to determine the game version based on the BetaKey.
	/// </summary>
	/// <param name="installPath">The game installation path (e.g., F:\Steam\steamapps\common\GarrysMod)</param>
	/// <returns>"gmod_x86-64" if 64-bit, "gmod_i386" if 32-bit, or null if cannot be determined</returns>
	private static string? GetInstallTypeFromSteamAcf(string installPath)
	{
		try
		{
			// Navigate up from installPath to find the steamapps directory
			// installPath is typically: .../steamapps/common/GarrysMod
			var installDir = new DirectoryInfo(installPath);
			if (installDir.Parent?.Name != "common") return null;
			if (installDir.Parent.Parent?.Name != "steamapps") return null;

			var steamappsDir = installDir.Parent.Parent.FullName;
			var acfPath = Path.Combine(steamappsDir, "appmanifest_4000.acf");

			if (!File.Exists(acfPath)) return null;

			var acfContent = File.ReadAllText(acfPath);

			// Look for BetaKey in UserConfig or MountedConfig sections
			// Pattern: "BetaKey"		"value"
			var betaKeyMatch = Regex.Match(acfContent, @"""BetaKey""\s+""([^""]+)""");
			if (!betaKeyMatch.Success) return null;

			var betaKey = betaKeyMatch.Groups[1].Value;

			return betaKey switch
			{
				"x86-64" => "gmod_x86-64",
				"public" => "gmod_i386",
				_ => null
			};
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Error reading Steam ACF manifest: {ex.Message}");
			return null;
		}
	}

	/// <summary>
	/// Get the path to the game executable (gmod.exe or hl2.exe) within the current installation.
	/// </summary>
	/// <returns>The full path to the executable, or null if not found.</returns>
	public static string? FindGameExecutable() => FindGameExecutable(GarrysModUtility.GetThisInstallFolder());

	/// <summary>The game executable of an installation, or null.</summary>
	public static string? FindGameExecutable(string execPath)
	{
		// gmod_win64.exe is the 64-bit game now; bin/win64/gmod.exe was the
		// x86-64 branch's, and an installation updated from that keeps the old
		// file, which no longer matches the game's other binaries.
		var candidates = new[]
		{
			Path.Combine(execPath, "patcherlauncher.exe"),
			Path.Combine(execPath, "gmod_win64.exe"),
			Path.Combine(execPath, "bin", "win64", "gmod.exe"),
			Path.Combine(execPath, "bin", "gmod.exe"),
			Path.Combine(execPath, "gmod.exe"),
			Path.Combine(execPath, "hl2.exe")
		};
		return candidates.FirstOrDefault(File.Exists);
	}

	private static IEnumerable<string> GetOneDriveRoots()
	{
		var candidateRoots = new[]
		{
			Environment.GetEnvironmentVariable("OneDrive"),
			Environment.GetEnvironmentVariable("OneDriveConsumer"),
			Environment.GetEnvironmentVariable("OneDriveCommercial")
		};

		foreach (var candidateRoot in candidateRoots)
		{
			if (string.IsNullOrWhiteSpace(candidateRoot))
			{
				continue;
			}

			string normalizedRoot;
			try
			{
				normalizedRoot = NormalizePath(candidateRoot);
			}
			catch
			{
				continue;
			}

			yield return normalizedRoot;
		}
	}

	private static bool IsChildPathOf(string path, string parentPath)
	{
		var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		return path.StartsWith(parentPath + Path.DirectorySeparatorChar, comparison) ||
			path.StartsWith(parentPath + Path.AltDirectorySeparatorChar, comparison);
	}

	private static string NormalizePath(string path)
	{
		return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
	}

	private static bool PathsEqual(string left, string right)
	{
		var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		return string.Equals(NormalizePath(left), NormalizePath(right), comparison);
	}
}