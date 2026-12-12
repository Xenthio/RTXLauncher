using RTXLauncher.Core.Utilities;

namespace RTXLauncher.Core.Tests.Utilities;

public class GarrysModUtilityTests : IDisposable
{
	private readonly string _root = Path.Combine(Path.GetTempPath(), $"RTXLauncherGmodTests_{Guid.NewGuid()}");

	public void Dispose()
	{
		if (Directory.Exists(_root))
		{
			Directory.Delete(_root, true);
		}
	}

	private string Write(string install, string relativePath, string content = "x")
	{
		var path = Path.Combine(_root, install, relativePath);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, content);
		return path;
	}

	// The main branch as it is now: both games, the 64-bit one's executable in the root.
	private string Vanilla()
	{
		Write("vanilla", "garrysmod/gameinfo.txt");
		Write("vanilla", "gmod.exe");
		Write("vanilla", "gmod_win64.exe", "new");
		Write("vanilla", "bin/shaderapidx9.dll");
		Write("vanilla", "bin/win64/shaderapidx9.dll", "new");
		Write("vanilla", "bin/win64/chromium/cef.pak", "new");
		return Path.Combine(_root, "vanilla");
	}

	[Fact]
	public void Has64BitBinaries_TakesTheExecutableInTheRootOrInWin64()
	{
		Assert.True(GarrysModUtility.Has64BitBinaries(Vanilla()));
		Assert.Equal("gmod_x86-64", GarrysModUtility.GetInstallType(Vanilla()));

		Write("branch", "bin/win64/gmod.exe");
		Write("branch", "bin/win64/shaderapidx9_orig.dll");
		Assert.True(GarrysModUtility.Has64BitBinaries(Path.Combine(_root, "branch")));

		Write("old", "gmod.exe");
		Write("old", "bin/shaderapidx9.dll");
		Assert.False(GarrysModUtility.Has64BitBinaries(Path.Combine(_root, "old")));
	}

	[Fact]
	public void Add64BitBinaries_GivesA32BitInstallationTheGameOfTheVanillaOne()
	{
		var vanilla = Vanilla();
		Write("install", "garrysmod/gameinfo.txt");
		Write("install", "gmod.exe");
		Write("install", "bin/shaderapidx9.dll", "mine");
		var kept = Write("install", "bin/win64/gmsv_addon.dll", "mine");
		var install = Path.Combine(_root, "install");

		Assert.True(GarrysModUtility.Add64BitBinaries(vanilla, install));

		Assert.True(GarrysModUtility.Has64BitBinaries(install));
		Assert.Equal("new", File.ReadAllText(Path.Combine(install, "gmod_win64.exe")));
		Assert.Equal("new", File.ReadAllText(Path.Combine(install, "bin", "win64", "chromium", "cef.pak")));
		Assert.Equal("mine", File.ReadAllText(kept));
		Assert.Equal("mine", File.ReadAllText(Path.Combine(install, "bin", "shaderapidx9.dll")));
	}

	[Fact]
	public void Add64BitBinaries_FailsWithoutAVanillaInstallationThatHasThem()
	{
		Write("install", "gmod.exe");
		Write("old", "gmod.exe");
		var install = Path.Combine(_root, "install");

		Assert.False(GarrysModUtility.Add64BitBinaries(null, install));
		Assert.False(GarrysModUtility.Add64BitBinaries(Path.Combine(_root, "old"), install));
		Assert.False(GarrysModUtility.Add64BitBinaries(install, install));
		Assert.False(Directory.Exists(Path.Combine(install, "bin")));
	}

	[Fact]
	public void FindGameExecutable_PrefersTheRootExecutableToTheOldBranchOne()
	{
		var stale = Write("install", "bin/win64/gmod.exe");
		Write("install", "gmod.exe");
		var install = Path.Combine(_root, "install");
		Assert.Equal(Path.GetFullPath(stale), Path.GetFullPath(GarrysModUtility.FindGameExecutable(install)!));

		var current = Write("install", "gmod_win64.exe");
		Assert.Equal(Path.GetFullPath(current), Path.GetFullPath(GarrysModUtility.FindGameExecutable(install)!));
	}
}
