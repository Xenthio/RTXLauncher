using System.Text.Json;
using RTXLauncher.Core.Services;

namespace RTXLauncher.Core.Tests.Services;

public class Hl2RtxMountServiceTests : IDisposable
{
	private readonly string _testRoot = Path.Combine(
		Path.GetTempPath(), $"RTXLauncherHl2RtxTests_{Guid.NewGuid():N}");

	public void Dispose()
	{
		if (Directory.Exists(_testRoot))
		{
			Directory.Delete(_testRoot, true);
		}
	}

	[Fact]
	public void ValidateLayoutAndBuildMountEntries_UseStablePriorityOrder()
	{
		var (installPath, gmodPath) = CreateValidLayout();

		var layout = Hl2RtxMountService.ValidateLayout(installPath, gmodPath);
		var entries = Hl2RtxMountService.BuildMountEntries(layout);

		Assert.Equal(
			["lamarr_hack", "new_rtx_hands"],
			layout.CustomContentPaths.Select(Path.GetFileName));
		Assert.Equal(Hl2RtxMountService.LamarrPathId, entries[0].Key);
		Assert.Equal(Hl2RtxMountService.HandsPathId, entries[1].Key);
		Assert.Equal(Hl2RtxMountService.BasePathId, entries[^2].Key);
		Assert.Equal(Hl2RtxMountService.Hl2MiscPathId, entries[^1].Key);
		Assert.Equal(
			Path.Combine(installPath, "hl2"),
			entries[^1].Value);
	}

	[Fact]
	public void BuildOverlay_MergesDirectoriesAndPrefersCustomContent()
	{
		var (installPath, gmodPath) = CreateValidLayout();
		var baseContent = Path.Combine(installPath, "hl2rtx");
		var lamarr = Path.Combine(baseContent, "custom", "lamarr_hack");
		WriteFile(Path.Combine(baseContent, "models", "shared", "base.txt"), "base");
		WriteFile(Path.Combine(lamarr, "models", "shared", "custom.txt"), "custom");
		WriteFile(Path.Combine(baseContent, "models", "duplicate.txt"), "base");
		WriteFile(Path.Combine(lamarr, "models", "duplicate.txt"), "custom");
		WriteFile(Path.Combine(baseContent, "materials", "vgui", "ignored.vmt"), "ignored");
		WriteFile(Path.Combine(baseContent, "materials", "models", "kept.vmt"), "kept");

		var layout = Hl2RtxMountService.ValidateLayout(installPath, gmodPath);
		var overlay = Path.Combine(_testRoot, "overlay");
		var manifestPath = Hl2RtxMountService.BuildOverlay(layout, overlay);

		Assert.Equal("custom", File.ReadAllText(Path.Combine(overlay, "models", "duplicate.txt")));
		Assert.Equal("base", File.ReadAllText(Path.Combine(overlay, "models", "shared", "base.txt")));
		Assert.Equal("custom", File.ReadAllText(Path.Combine(overlay, "models", "shared", "custom.txt")));
		Assert.False(Directory.Exists(Path.Combine(overlay, "materials", "vgui")));
		Assert.Equal("kept", File.ReadAllText(Path.Combine(overlay, "materials", "models", "kept.vmt")));
		Assert.True(File.GetAttributes(Path.Combine(overlay, "models", "duplicate.txt"))
			.HasFlag(FileAttributes.ReparsePoint));

		using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
		Assert.Equal(
			Hl2RtxMountService.ContractVersion,
			manifest.RootElement.GetProperty("contractVersion").GetInt32());
	}

	[Fact]
	public void BuildOverlay_GivesModelsTheirSoftwareVtxOrder()
	{
		var (installPath, gmodPath) = CreateValidLayout();
		var baseModels = Path.Combine(installPath, "hl2rtx", "models");
		// Loose model: the two files differ, so the link goes to the .sw.vtx.
		File.WriteAllBytes(Combine(baseModels, "props", "loose.mdl"), Mdl(5));
		File.WriteAllBytes(Combine(baseModels, "props", "loose.dx90.vtx"), Vtx(5, 1));
		File.WriteAllBytes(Combine(baseModels, "props", "loose.sw.vtx"), Vtx(5, 2));
		// Skinned on the CPU as it is, by a bone the model does not have: left alone.
		File.WriteAllBytes(Combine(baseModels, "props", "boned.mdl"), Mdl(6, bones: 60));
		File.WriteAllBytes(Combine(baseModels, "props", "boned.dx90.vtx"), Vtx(6, 1));
		File.WriteAllBytes(Combine(baseModels, "props", "boned.sw.vtx"), Vtx(6, 2, bones: [70]));
		// Skinned on the CPU as it is: made hardware skinned.
		File.WriteAllBytes(Combine(baseModels, "props", "skinned.mdl"), Mdl(4, bones: 60));
		File.WriteAllBytes(Combine(baseModels, "props", "skinned.dx90.vtx"), Vtx(4, 1));
		File.WriteAllBytes(Combine(baseModels, "props", "skinned.sw.vtx"), Vtx(4, 2, bones: [57, 2]));
		WriteVpk(Path.Combine(installPath, "hl2", "hl2_misc_dir.vpk"),
			new Dictionary<string, byte[]>
			{
				["models/props_c17/packed.mdl"] = Mdl(7),
				["models/props_c17/packed.dx90.vtx"] = Vtx(7, 1),
				["models/props_c17/packed.sw.vtx"] = Vtx(7, 2),
				["models/props_c17/same.mdl"] = Mdl(8),
				["models/props_c17/same.dx90.vtx"] = Vtx(8, 1),
				["models/props_c17/same.sw.vtx"] = Vtx(8, 1),
				// Garry's Mod has another build of these: they are written whole.
				["models/props_c17/other.mdl"] = Mdl(9),
				["models/props_c17/other.vvd"] = [1, 2, 3],
				["models/props_c17/other.dx90.vtx"] = Vtx(9, 1),
				["models/props_c17/other.sw.vtx"] = Vtx(9, 2),
				["models/weapons/w_other.mdl"] = Mdl(11),
				["models/weapons/w_other.dx90.vtx"] = Vtx(11, 1),
				["models/weapons/w_other.sw.vtx"] = Vtx(11, 2),
				// A loose model of the same name wins over the VPK's.
				["models/props/loose.mdl"] = Mdl(5),
				["models/props/loose.dx90.vtx"] = Vtx(5, 1),
				["models/props/loose.sw.vtx"] = Vtx(5, 4),
			});
		WriteVpk(Path.Combine(gmodPath, "sourceengine", "hl2_misc_dir.vpk"),
			new Dictionary<string, byte[]>
			{
				["models/props_c17/packed.mdl"] = Mdl(7),
			});
		WriteVpk(Path.Combine(gmodPath, "garrysmod", "garrysmod_dir.vpk"),
			new Dictionary<string, byte[]>
			{
				["models/props_c17/other.mdl"] = Mdl(10),
				["models/weapons/w_other.mdl"] = Mdl(12),
			});

		var layout = Hl2RtxMountService.ValidateLayout(installPath, gmodPath);
		var overlay = Path.Combine(_testRoot, "overlay");
		Hl2RtxMountService.BuildOverlay(layout, overlay);

		var models = Path.Combine(overlay, "models");
		Assert.Equal(Vtx(5, 2), File.ReadAllBytes(Path.Combine(models, "props", "loose.dx90.vtx")));
		Assert.Equal(Vtx(6, 1), File.ReadAllBytes(Path.Combine(models, "props", "boned.dx90.vtx")));
		// Marked hardware skinned, its vertex on a palette of its two bones,
		// and its strip loading the mark, the model's 60 bones, then the palette.
		var software = Vtx(4, 2, bones: [57, 2]);
		var skinned = File.ReadAllBytes(Path.Combine(models, "props", "skinned.dx90.vtx"));
		Assert.Equal(software.Length + (3 + 60 + 2) * 8, skinned.Length);
		Assert.Equal(2, skinned[73 + 24]);
		Assert.Equal(new byte[] { 1, 0, 0 }, skinned[(125 + 6)..(125 + 9)]);
		Assert.Equal(3 + 60 + 2, BitConverter.ToInt32(skinned, 98 + 19));
		Assert.Equal(software.Length, 98 + BitConverter.ToInt32(skinned, 98 + 23));
		var loads = Enumerable.Range(0, 3 + 60 + 2)
			.Select(i => (Matrix: BitConverter.ToInt32(skinned, software.Length + i * 8),
				Bone: BitConverter.ToInt32(skinned, software.Length + i * 8 + 4)))
			.ToArray();
		Assert.All(loads[..3], load => Assert.Equal((1, 0), load));
		Assert.Equal(Enumerable.Range(0, 60).Select(bone => (1, bone)), loads[3..63]);
		Assert.Equal(new[] { (0, 2), (1, 57) }, loads[63..]);
		Assert.Equal(software, File.ReadAllBytes(Path.Combine(baseModels, "props", "skinned.sw.vtx")));
		Assert.Equal(Vtx(7, 2), File.ReadAllBytes(Path.Combine(models, "props_c17", "packed.dx90.vtx")));
		Assert.False(File.Exists(Path.Combine(models, "props_c17", "same.dx90.vtx")));
		Assert.Equal(Vtx(9, 2), File.ReadAllBytes(Path.Combine(models, "props_c17", "other.dx90.vtx")));
		Assert.Equal(Mdl(9), File.ReadAllBytes(Path.Combine(models, "props_c17", "other.mdl")));
		Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(models, "props_c17", "other.vvd")));
		Assert.Equal(Mdl(11), File.ReadAllBytes(Path.Combine(models, "weapons", "w_other.mdl")));
		// Nothing was written into the game the overlay links to.
		Assert.Equal(Vtx(5, 1), File.ReadAllBytes(Path.Combine(baseModels, "props", "loose.dx90.vtx")));
		Assert.False(Directory.Exists(Path.Combine(baseModels, "props_c17")));
	}

	[Fact]
	public void LegacyMaterials_ResolveAsDirectX7Does()
	{
		// The Combine soldier's: another sheet below DirectX 9.
		var resolved = Hl2RtxLegacyMaterials.Resolve("""
			"VertexLitGeneric"
			{
				"$bumpmap" "models/combine_soldier/combinesoldier_normal"
				// Use separate self-illum mask on Pre DX9 hardware
				">=dx90_20b"
				{
					"$baseTexture" "Models/Combine_soldier/combinesoldier_noalpha"
					"$selfillummask" "Models/Combine_soldier/combinesoldierselfillummask"
				}
				"<dx90_20b"
				{
					"$baseTexture" "Models/Combine_soldier/combinesoldiersheet"
				}
			}
			""");
		Assert.NotNull(resolved);
		Assert.Contains("\"$baseTexture\" \"Models/Combine_soldier/combinesoldiersheet\"", resolved);
		Assert.Contains("$bumpmap", resolved);
		Assert.DoesNotContain("noalpha", resolved);
		Assert.DoesNotContain("dx90", resolved);

		// The shader's own fallback replaces the value; another shader's does not apply.
		resolved = Hl2RtxLegacyMaterials.Resolve(
			"UnlitGeneric { $basetexture cable/cable UnlitGeneric_DX6 { $basetexture cable/cable_dx6 } Other_DX6 { $basetexture no } }");
		Assert.NotNull(resolved);
		Assert.Contains("\"$basetexture\" \"cable/cable_dx6\"", resolved);
		Assert.DoesNotContain("\"cable/cable\"", resolved);

		// Nothing to resolve, or the same texture either way: left to the game's file.
		Assert.Null(Hl2RtxLegacyMaterials.Resolve("\"VertexLitGeneric\" { \"$basetexture\" \"a\" }"));
		Assert.Null(Hl2RtxLegacyMaterials.Resolve(
			"\"VertexLitGeneric\" { \"$basetexture\" \"a\" \"<dx90\" { \"$bumpmap\" \"b\" } }"));
		Assert.Null(Hl2RtxLegacyMaterials.Resolve("not a material"));
	}

	[Fact]
	public void BuildOverlay_CarriesMaterialsAsDirectX7ResolvesThem()
	{
		var (installPath, gmodPath) = CreateValidLayout();
		static byte[] Text(string text) => System.Text.Encoding.Latin1.GetBytes(text);
		WriteVpk(Path.Combine(installPath, "hl2", "hl2_misc_dir.vpk"),
			new Dictionary<string, byte[]>
			{
				["materials/models/soldier/sheet.vmt"] =
					Text("VertexLitGeneric { $basetexture a \"<dx90\" { $basetexture b } }"),
				["materials/models/soldier/plain.vmt"] = Text("VertexLitGeneric { $basetexture a }"),
			});

		var layout = Hl2RtxMountService.ValidateLayout(installPath, gmodPath);
		var overlay = Path.Combine(_testRoot, "overlay");
		Hl2RtxMountService.BuildOverlay(layout, overlay);

		var soldier = Path.Combine(overlay, "materials", "models", "soldier");
		Assert.Contains("\"$basetexture\" \"b\"", File.ReadAllText(Path.Combine(soldier, "sheet.vmt")));
		Assert.False(File.Exists(Path.Combine(soldier, "plain.vmt")));
	}

	[Fact]
	public void HardwareSkinned_MarksAFlexedGroupDeltaFlexed()
	{
		var face = Vtx(4, 2, bones: [57, 2]);
		face[73 + 24] = 1; // flexed, skinned on the CPU
		Assert.Equal(7, Hl2RtxSoftwareVtx.HardwareSkinned(face, 60)![73 + 24]);
		Assert.Equal(2, Hl2RtxSoftwareVtx.HardwareSkinned(Vtx(4, 2, bones: [57, 2]), 60)![73 + 24]);
	}

	[Fact]
	public void BuildOverlay_CarriesTheTexturesGarrysModHasItsOwnOf()
	{
		var (installPath, gmodPath) = CreateValidLayout();
		WriteVpk(Path.Combine(installPath, "hl2", "hl2_textures_dir.vpk"),
			new Dictionary<string, byte[]>
			{
				["materials/models/zombie_classic/sheet.vtf"] = [1, 2, 3],
				["materials/models/zombie_classic/same.vtf"] = [4, 5],
				["materials/decals/blood1.vtf"] = [6],
				["materials/console/background.vtf"] = [7],
				["materials/models/weapons/w_physics/w_physics_sheet2.vtf"] = [8],
			});
		WriteVpk(Path.Combine(gmodPath, "garrysmod", "garrysmod_dir.vpk"),
			new Dictionary<string, byte[]>
			{
				["materials/models/zombie_classic/sheet.vtf"] = [9, 9, 9],
				["materials/models/zombie_classic/same.vtf"] = [4, 5],
				["materials/decals/blood1.vtf"] = [9],
				["materials/console/background.vtf"] = [9],
				["materials/models/weapons/w_physics/w_physics_sheet2.vtf"] = [9],
				["materials/models/gmod/own.vtf"] = [9],
			});

		var layout = Hl2RtxMountService.ValidateLayout(installPath, gmodPath);
		var overlay = Path.Combine(_testRoot, "overlay");
		Hl2RtxMountService.BuildOverlay(layout, overlay);

		var materials = Path.Combine(overlay, "materials");
		Assert.Equal(new byte[] { 1, 2, 3 },
			File.ReadAllBytes(Path.Combine(materials, "models", "zombie_classic", "sheet.vtf")));
		Assert.Equal(new byte[] { 6 }, File.ReadAllBytes(Path.Combine(materials, "decals", "blood1.vtf")));
		Assert.False(File.Exists(Path.Combine(materials, "models", "zombie_classic", "same.vtf")));
		Assert.False(File.Exists(Path.Combine(materials, "console", "background.vtf")));
		Assert.False(File.Exists(Path.Combine(materials, "models", "weapons", "w_physics", "w_physics_sheet2.vtf")));
		Assert.False(File.Exists(Path.Combine(materials, "models", "gmod", "own.vtf")));
	}

	[Fact]
	public void BuildOverlay_GivesTheWeaponsHalfLife2ViewModels()
	{
		var (installPath, gmodPath) = CreateValidLayout();
		var weapons = Path.Combine(installPath, "hl2rtx", "models", "weapons");
		File.WriteAllBytes(Combine(weapons, "v_smg1.mdl"), Mdl(21));
		File.WriteAllBytes(Combine(weapons, "v_smg1.vvd"), [4, 5]);
		File.WriteAllBytes(Combine(weapons, "V_bugbait.mdl"), Mdl(22));
		File.WriteAllBytes(Combine(weapons, "v_pistol.vvd"), [6]); // no model
		File.WriteAllBytes(Combine(weapons, "v_other.mdl"), Mdl(23)); // not a Garry's Mod weapon's

		var layout = Hl2RtxMountService.ValidateLayout(installPath, gmodPath);
		var overlay = Path.Combine(_testRoot, "overlay");
		Hl2RtxMountService.BuildOverlay(layout, overlay);

		var models = Path.Combine(overlay, "models", "weapons");
		Assert.Equal(Mdl(21), File.ReadAllBytes(Path.Combine(models, "c_smg1.mdl")));
		Assert.Equal(new byte[] { 4, 5 }, File.ReadAllBytes(Path.Combine(models, "c_smg1.vvd")));
		Assert.Equal(Mdl(22), File.ReadAllBytes(Path.Combine(models, "c_bugbait.mdl")));
		Assert.False(File.Exists(Path.Combine(models, "c_pistol.vvd")));
		Assert.False(File.Exists(Path.Combine(models, "c_other.mdl")));
		Assert.True(File.Exists(Path.Combine(models, "v_smg1.mdl")));
		// Nothing was written into the game the overlay links to.
		Assert.False(File.Exists(Path.Combine(weapons, "c_smg1.mdl")));
	}

	[Fact]
	public void BuildOverlay_GivesThePhysicsGunTheGravityGunInThePlayersColour()
	{
		// A model with two textures, named after their entries.
		static byte[] Model(params string[] textures)
		{
			var names = string.Concat(textures.Select(texture => texture + "\0"));
			var mdl = new byte[408 + textures.Length * 64 + names.Length];
			"IDST"u8.CopyTo(mdl);
			System.Text.Encoding.ASCII.GetBytes(names).CopyTo(mdl, 408 + textures.Length * 64);
			var name = 408 + textures.Length * 64;
			for (var i = 0; i < textures.Length; i++)
			{
				BitConverter.TryWriteBytes(mdl.AsSpan(408 + i * 64), name - (408 + i * 64));
				name += textures[i].Length + 1;
			}
			BitConverter.TryWriteBytes(mdl.AsSpan(204), textures.Length);
			BitConverter.TryWriteBytes(mdl.AsSpan(208), 408);
			BitConverter.TryWriteBytes(mdl.AsSpan(76), mdl.Length);
			return mdl;
		}
		static string Texture(byte[] mdl, int index)
		{
			var entry = BitConverter.ToInt32(mdl, 208) + index * 64;
			var name = entry + BitConverter.ToInt32(mdl, entry);
			return System.Text.Encoding.ASCII.GetString(mdl, name, Array.IndexOf(mdl, (byte)0, name) - name);
		}

		var (installPath, gmodPath) = CreateValidLayout();
		var weapons = Path.Combine(installPath, "hl2rtx", "models", "weapons");
		var gravityGun = Model("v_physcannon_sheet", "v_hand_sheet");
		File.WriteAllBytes(Combine(weapons, "v_physcannon.mdl"), gravityGun);
		File.WriteAllBytes(Combine(weapons, "v_physcannon.vvd"), [7]);

		var layout = Hl2RtxMountService.ValidateLayout(installPath, gmodPath);
		var overlay = Path.Combine(_testRoot, "overlay");
		Hl2RtxMountService.BuildOverlay(layout, overlay);

		var models = Path.Combine(overlay, "models", "weapons");
		var physicsGun = File.ReadAllBytes(Path.Combine(models, "c_superphyscannon.mdl"));
		Assert.Equal("rtxlauncher_physgun_sheet", Texture(physicsGun, 0));
		Assert.Equal("v_hand_sheet", Texture(physicsGun, 1));
		Assert.Equal(physicsGun.Length, BitConverter.ToInt32(physicsGun, 76));
		Assert.Equal(gravityGun.AsSpan(408 + 128).ToArray(), physicsGun.AsSpan(408 + 128, gravityGun.Length - 536).ToArray());
		Assert.Equal(new byte[] { 7 }, File.ReadAllBytes(Path.Combine(models, "c_superphyscannon.vvd")));
		// The gravity gun itself, and the game the overlay links to, as they were.
		Assert.Equal(gravityGun, File.ReadAllBytes(Path.Combine(models, "c_physcannon.mdl")));
		Assert.Equal(gravityGun, File.ReadAllBytes(Path.Combine(weapons, "v_physcannon.mdl")));
		Assert.False(File.Exists(Path.Combine(weapons, "c_superphyscannon.mdl")));

		var materials = Path.Combine(overlay, "materials", "models", "weapons");
		var material = File.ReadAllText(Path.Combine(materials, "v_physcannon", "rtxlauncher_physgun_sheet.vmt"));
		Assert.Contains("v_physcannon_sheet", material);
		Assert.Contains("resultVar $remixemissivecolor", material);
		Assert.Contains("resultVar $remixtransmittancecolor", material);
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(material, "PlayerWeaponColor"));
		Assert.Contains("$remixemissivecolor", File.ReadAllText(Path.Combine(materials, "w_physics", "w_physics_sheet2.vmt")));

		Assert.Null(Hl2RtxMountService.WithTextureName(gravityGun, "other", "x"));
		Assert.Null(Hl2RtxMountService.WithTextureName(Mdl(1), "v_physcannon_sheet", "x"));
	}

	[Fact]
	public void ViewModelScript_IsWrittenAndRemovedWithTheOverlay()
	{
		var addon = Path.Combine(_testRoot, "addon");
		Directory.CreateDirectory(Path.Combine(addon, "lua", "autorun"));
		var other = Path.Combine(addon, "lua", "autorun", "other.lua");
		File.WriteAllText(other, "-- the addon's own");

		Hl2RtxMountService.WriteViewModelScript(addon);
		var script = Path.Combine(addon, Hl2RtxMountService.ViewModelScriptPath);
		Assert.Contains("weapon_smg1", File.ReadAllText(script));
		Assert.Contains("RunConsoleCommand(\"r_lod\", \"0\")", File.ReadAllText(script));
		Assert.StartsWith("--", File.ReadAllText(script));

		Hl2RtxMountService.RemoveGeneratedOverlay(addon);
		Assert.False(File.Exists(script));
		Assert.True(File.Exists(other));

		File.Delete(other);
		Hl2RtxMountService.WriteViewModelScript(addon);
		Hl2RtxMountService.RemoveGeneratedOverlay(addon);
		Assert.False(Directory.Exists(Path.Combine(addon, "lua")));
		Assert.True(Directory.Exists(addon));
	}

	[Fact]
	public void ValidateLayout_RejectsOutdatedCompatibilityAddon()
	{
		var (installPath, gmodPath) = CreateValidLayout();
		var contractPath = Path.Combine(
			gmodPath, "garrysmod", "addons", "mount-hl2rtx",
			"rtxlauncher-mount-contract.json");
		File.WriteAllText(contractPath, "{\"name\":\"hl2rtx\",\"version\":0}");

		var exception = Assert.Throws<InvalidOperationException>(() =>
			Hl2RtxMountService.ValidateLayout(installPath, gmodPath));

		Assert.Contains("latest Fixes package", exception.Message);
	}

	[Fact]
	public void ValidateLayout_RequiresAddonOnlyWithoutOpenRemixProxy()
	{
		var (installPath, gmodPath) = CreateValidLayout();
		Directory.Delete(Path.Combine(
			gmodPath, "garrysmod", "addons", "mount-hl2rtx"), true);

		var exception = Assert.Throws<InvalidOperationException>(() =>
			Hl2RtxMountService.ValidateLayout(installPath, gmodPath));
		Assert.Contains("addon is missing", exception.Message);

		WriteFile(Path.Combine(gmodPath, "bin", "win64", "shaderapidx9_orig.dll"), "game");
		WriteFile(Path.Combine(gmodPath, "bin", "win64", "shaderapidx9.dll"),
			"proxy loading shaderapidx9_orig.dll");

		var layout = Hl2RtxMountService.ValidateLayout(installPath, gmodPath);
		Assert.EndsWith("mount-hl2rtx", layout.CompatibilityAddonPath);
	}

	[Fact]
	public void GetMountValidationErrors_AcceptsCompleteActivatedMount()
	{
		var (installPath, gmodPath) = CreateValidLayout();
		var layout = Hl2RtxMountService.ValidateLayout(installPath, gmodPath);
		Hl2RtxMountService.BuildOverlay(
			layout, layout.CompatibilityAddonPath);

		var remixMountPath = Path.Combine(
			gmodPath, "rtx-remix", "mods", "mount-hl2rtx-hl2rtx");
		WriteFile(Path.Combine(remixMountPath, "mod.usda"), "#usda 1.0");
		var mountConfigPath = Path.Combine(
			gmodPath, "garrysmod", "cfg", "mount.cfg");
		var mountConfig = MountConfigService.UpdateManagedEntries(
			"\"mountcfg\"\r\n{\r\n}\r\n",
			Hl2RtxMountService.BuildMountEntries(layout));
		WriteFile(mountConfigPath, mountConfig);

		var errors = Hl2RtxMountService.GetMountValidationErrors(
			layout, remixMountPath, mountConfigPath);

		Assert.Empty(errors);
	}

	[Fact]
	public void GetMountValidationErrors_ReportsMissingActivatedPaths()
	{
		var (installPath, gmodPath) = CreateValidLayout();
		var layout = Hl2RtxMountService.ValidateLayout(installPath, gmodPath);
		var remixMountPath = Path.Combine(
			gmodPath, "rtx-remix", "mods", "mount-hl2rtx-hl2rtx");
		var mountConfigPath = Path.Combine(
			gmodPath, "garrysmod", "cfg", "mount.cfg");

		var errors = Hl2RtxMountService.GetMountValidationErrors(
			layout, remixMountPath, mountConfigPath);

		Assert.Contains(errors, error => error.Contains("Overlay manifest"));
		Assert.Contains(errors, error => error.Contains("model overlay"));
		Assert.Contains(errors, error => error.Contains("Remix mod mount"));
		Assert.Contains(errors, error => error.Contains("mount.cfg"));
	}

	private (string InstallPath, string GmodPath) CreateValidLayout()
	{
		var installPath = Path.Combine(_testRoot, "Half-Life 2 RTX");
		var gmodPath = Path.Combine(_testRoot, "Game");
		WriteVpk(Path.Combine(installPath, "hl2", "hl2_misc_dir.vpk"),
			new Dictionary<string, byte[]>());
		WriteFile(Path.Combine(
			installPath, "hl2rtx", "custom", "lamarr_hack",
			"models", "headcrabclassic.mdl"), "mdl");
		WriteFile(Path.Combine(
			installPath, "hl2rtx", "custom", "new_rtx_hands",
			"models", "weapons", "v_crowbar.mdl"), "mdl");
		WriteFile(Path.Combine(
			gmodPath, "garrysmod", "addons", "mount-hl2rtx",
			"rtxlauncher-mount-contract.json"),
			"{\"name\":\"hl2rtx\",\"version\":1}");
		return (installPath, gmodPath);
	}

	private static string Combine(params string[] parts)
	{
		var path = Path.Combine(parts);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		return path;
	}

	private static byte[] Mdl(int checksum, int bones = 1)
	{
		var mdl = new byte[160];
		BitConverter.GetBytes(checksum).CopyTo(mdl, 8);
		BitConverter.GetBytes(bones).CopyTo(mdl, 156);
		return mdl;
	}

	// One body part, model, LOD, mesh, strip group, strip and vertex
	// (OptimizedModel); with bones, the vertex is on them and the group is not
	// hardware skinned.
	private static byte[] Vtx(int checksum, byte order, byte[]? bones = null)
	{
		var vtx = new byte[36 + 8 + 8 + 12 + 9 + 25 + 27 + 9 + 1];
		void Int(int offset, int value) => BitConverter.GetBytes(value).CopyTo(vtx, offset);
		Int(16, checksum);
		Int(28, 1); Int(32, 36);          // body parts
		Int(36, 1); Int(40, 8);           // models, from the body part
		Int(44, 1); Int(48, 8);           // LODs, from the model
		Int(52, 1); Int(56, 12);          // meshes, from the LOD
		Int(64, 1); Int(68, 9);           // strip groups, from the mesh
		Int(73, 1); Int(73 + 4, 25 + 27);  // vertices, from the group
		Int(73 + 16, 1); Int(73 + 20, 25); // strips, from the group
		vtx[73 + 24] = (byte)(bones == null ? 2 : 0);
		vtx[125 + 3] = (byte)(bones?.Length ?? 1);
		bones?.CopyTo(vtx, 125 + 6);
		vtx[^1] = order;
		return vtx;
	}

	// A version 1 VPK whose files all sit in the directory file itself.
	private static void WriteVpk(string path, Dictionary<string, byte[]> files)
	{
		using var tree = new MemoryStream();
		using var data = new MemoryStream();
		void Text(string value)
		{
			tree.Write(System.Text.Encoding.Latin1.GetBytes(value));
			tree.WriteByte(0);
		}
		foreach (var byExtension in files.GroupBy(file => file.Key[(file.Key.IndexOf('.') + 1)..]))
		{
			Text(byExtension.Key);
			foreach (var byFolder in byExtension.GroupBy(file => file.Key[..file.Key.LastIndexOf('/')]))
			{
				Text(byFolder.Key);
				foreach (var file in byFolder)
				{
					var name = file.Key[(file.Key.LastIndexOf('/') + 1)..];
					Text(name[..name.IndexOf('.')]);
					tree.Write(BitConverter.GetBytes(0u));
					tree.Write(BitConverter.GetBytes((ushort)0));
					tree.Write(BitConverter.GetBytes((ushort)0x7fff));
					tree.Write(BitConverter.GetBytes((uint)data.Length));
					tree.Write(BitConverter.GetBytes((uint)file.Value.Length));
					tree.Write(BitConverter.GetBytes((ushort)0xffff));
					data.Write(file.Value);
				}
				Text("");
			}
			Text("");
		}
		Text("");
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		using var output = File.Create(path);
		output.Write(BitConverter.GetBytes(0x55aa1234u));
		output.Write(BitConverter.GetBytes(1u));
		output.Write(BitConverter.GetBytes((uint)tree.Length));
		tree.WriteTo(output);
		data.WriteTo(output);
	}

	private static void WriteFile(string path, string content)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, content);
	}
}
