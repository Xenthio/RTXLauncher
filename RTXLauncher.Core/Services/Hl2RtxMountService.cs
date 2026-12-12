using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RTXLauncher.Core.Utilities;

namespace RTXLauncher.Core.Services;

public sealed record Hl2RtxMountLayout(
	string InstallPath,
	string SourceContentPath,
	string Hl2MiscVpkPath,
	string CompatibilityAddonPath,
	IReadOnlyList<string> CustomContentPaths);

public static class Hl2RtxMountService
{
	public const int ContractVersion = 1;
	public const string BasePathId = "rtxlauncher_hl2rtx";
	public const string Hl2MiscPathId = "rtxlauncher_hl2rtx_hl2_misc";
	public const string LamarrPathId = "rtxlauncher_hl2rtx_custom_lamarr_hack";
	public const string HandsPathId = "rtxlauncher_hl2rtx_custom_new_rtx_hands";
	public const string ManifestFileName = ".rtxlauncher-hl2rtx-overlay.json";

	private static readonly string[] GeneratedRoots = { "models", "materials", "maps" };
	private static readonly HashSet<string> ExcludedMaterialFolders = new(
		new[] { "vgui", "dev", "editor", "perftest", "tools" },
		StringComparer.OrdinalIgnoreCase);

	public static Hl2RtxMountLayout ValidateLayout(
		string installPath, string gmodPath)
	{
		var sourceContentPath = Path.Combine(installPath, "hl2rtx");
		var hl2MiscVpkPath = Path.Combine(
			installPath, "hl2", "hl2_misc_dir.vpk");
		var addonPath = Path.Combine(
			gmodPath, "garrysmod", "addons", "mount-hl2rtx");
		var contractPath = Path.Combine(
			addonPath, "rtxlauncher-mount-contract.json");

		if (!Directory.Exists(sourceContentPath))
		{
			throw new DirectoryNotFoundException(
				$"Half-Life 2 RTX content was not found at: {sourceContentPath}");
		}
		if (!File.Exists(hl2MiscVpkPath))
		{
			throw new FileNotFoundException(
				"Half-Life 2 RTX's HL2 model VPK is missing.", hl2MiscVpkPath);
		}
		// The addon's code comes with the Fixes package, which an OpenRemix
		// installation (the shader API proxy) does not have or need: there the
		// folder only holds the generated overlay, and is made by the mount.
		if (!File.Exists(contractPath) && !IsOpenRemixInstall(gmodPath))
		{
			throw new InvalidOperationException(
				"The mount-hl2rtx addon is missing. Install or update the garrys-mod-rtx-remixed Fixes package before mounting Half-Life 2 RTX.");
		}

		if (File.Exists(contractPath))
		using (var contract = JsonDocument.Parse(File.ReadAllText(contractPath)))
		{
			var root = contract.RootElement;
			if (!root.TryGetProperty("name", out var name) ||
				name.GetString() != "hl2rtx" ||
				!root.TryGetProperty("version", out var version) ||
				version.GetInt32() != ContractVersion)
			{
				throw new InvalidOperationException(
					$"The mount-hl2rtx addon contract is incompatible. Install the latest Fixes package (required contract version {ContractVersion}).");
			}
		}

		var customRoot = Path.Combine(sourceContentPath, "custom");
		var customPaths = Directory.Exists(customRoot)
			? Directory.GetDirectories(customRoot)
				.OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
				.ToArray()
			: Array.Empty<string>();

		RequireCustomFile(
			customPaths, "lamarr_hack", "models", "headcrabclassic.mdl");
		RequireCustomFile(
			customPaths, "new_rtx_hands", "models", "weapons", "v_crowbar.mdl");

		return new Hl2RtxMountLayout(
			installPath,
			sourceContentPath,
			hl2MiscVpkPath,
			addonPath,
			customPaths);
	}

	public static IReadOnlyList<KeyValuePair<string, string>> BuildMountEntries(
		Hl2RtxMountLayout layout)
	{
		var entries = new List<KeyValuePair<string, string>>();
		foreach (var customPath in layout.CustomContentPaths)
		{
			entries.Add(new KeyValuePair<string, string>(
				CustomPathId(Path.GetFileName(customPath)), customPath));
		}
		entries.Add(new KeyValuePair<string, string>(
			BasePathId, layout.SourceContentPath));
		entries.Add(new KeyValuePair<string, string>(
			Hl2MiscPathId, Path.GetDirectoryName(layout.Hl2MiscVpkPath)!));
		return entries;
	}

	public static bool IsOpenRemixInstall(string gmodPath)
	{
		var win64 = ProxyUtility.GetWin64Folder(gmodPath);
		return ProxyUtility.IsDeployed(win64) || ProxyUtility.IsDisabled(win64);
	}

	public static string CustomPathId(string folderName)
	{
		var normalized = new StringBuilder();
		foreach (var character in folderName.ToLowerInvariant())
		{
			normalized.Append(char.IsLetterOrDigit(character) ? character : '_');
		}
		var component = normalized.ToString();
		if (component.Length == 0)
		{
			component = Convert.ToHexString(
				SHA256.HashData(Encoding.UTF8.GetBytes(folderName)))[..12].ToLowerInvariant();
		}
		return $"{BasePathId}_custom_{component}";
	}

	public static string BuildOverlay(Hl2RtxMountLayout layout, string stagingRoot)
	{
		Directory.CreateDirectory(stagingRoot);
		var sources = layout.CustomContentPaths
			.Concat(new[] { layout.SourceContentPath })
			.ToArray();

		foreach (var generatedRoot in GeneratedRoots)
		{
			var candidates = sources
				.Select(source => Path.Combine(source, generatedRoot))
				.Where(Directory.Exists)
				.ToArray();
			if (candidates.Length == 0)
			{
				continue;
			}

			var destination = Path.Combine(stagingRoot, generatedRoot);
			BuildMergedDirectory(
				generatedRoot, candidates, destination);
		}

		// Half-Life 2 RTX draws models from their .sw.vtx files; the mod's mesh
		// replacements are keyed by that geometry (Hl2RtxSoftwareVtx).
		var overlayModels = Path.Combine(stagingRoot, "models");
		var softwareVtxLinked = Hl2RtxSoftwareVtx.LinkLooseFiles(
			sources.Select(source => Path.Combine(source, "models")), overlayModels);
		var gmodPath = Path.GetFullPath(
			Path.Combine(layout.CompatibilityAddonPath, "..", "..", ".."));
		var softwareVtxExtracted = Hl2RtxSoftwareVtx.ExtractFromVpk(
			layout.Hl2MiscVpkPath, gmodPath, overlayModels);

		// And its view models for the weapons Garry's Mod has its own of.
		var viewModels = LinkViewModels(overlayModels, Path.Combine(stagingRoot, "materials"));

		// And materials as its DirectX level resolves them (Hl2RtxLegacyMaterials).
		var legacyMaterials = Hl2RtxLegacyMaterials.ExtractFromVpk(
			layout.Hl2MiscVpkPath, Path.Combine(stagingRoot, "materials"));

		// And its textures where Garry's Mod's packages have their own.
		var gameTextures = Hl2RtxLegacyMaterials.ExtractOverriddenTextures(
			Path.Combine(Path.GetDirectoryName(layout.Hl2MiscVpkPath)!, "hl2_textures_dir.vpk"),
			gmodPath, Path.Combine(stagingRoot, "materials"));

		var manifestPath = Path.Combine(stagingRoot, ManifestFileName);
		var manifest = new
		{
			gameTextures,
			softwareVtxLinked,
			softwareVtxExtracted,
			legacyMaterials,
			viewModels,
			contractVersion = ContractVersion,
			installPath = layout.InstallPath,
			baseContentPath = layout.SourceContentPath,
			hl2MiscVpkPath = layout.Hl2MiscVpkPath,
			customContentPaths = layout.CustomContentPaths,
			generatedRoots = GeneratedRoots
		};
		File.WriteAllText(
			manifestPath,
			JsonSerializer.Serialize(manifest, new JsonSerializerOptions
			{
				WriteIndented = true
			}),
			new UTF8Encoding(false));
		return manifestPath;
	}

	public static bool IsMounted(string gmodPath)
	{
		var addonPath = Path.Combine(
			gmodPath, "garrysmod", "addons", "mount-hl2rtx");
		var manifestPath = Path.Combine(addonPath, ManifestFileName);
		var mountConfigPath = Path.Combine(
			gmodPath, "garrysmod", "cfg", "mount.cfg");
		if (!File.Exists(manifestPath) || !File.Exists(mountConfigPath))
		{
			return false;
		}

		try
		{
			using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
			if (!manifest.RootElement.TryGetProperty(
					"contractVersion", out var version) ||
				version.GetInt32() != ContractVersion)
			{
				return false;
			}

			var bytes = File.ReadAllBytes(mountConfigPath);
			var content = MountConfigService.Decode(bytes, out _);
			return MountConfigService.ContainsManagedEntry(content, BasePathId) &&
				MountConfigService.ContainsManagedEntry(content, Hl2MiscPathId) &&
				Directory.Exists(Path.Combine(addonPath, "models"));
		}
		catch
		{
			return false;
		}
	}

	public static IReadOnlyList<string> GetMountValidationErrors(
		Hl2RtxMountLayout layout, string remixMountPath,
		string mountConfigPath)
	{
		var errors = new List<string>();
		if (!Directory.Exists(layout.CompatibilityAddonPath))
		{
			errors.Add(
				$"Compatibility addon folder is missing: {layout.CompatibilityAddonPath}");
		}

		var manifestPath = Path.Combine(
			layout.CompatibilityAddonPath, ManifestFileName);
		if (!File.Exists(manifestPath))
		{
			errors.Add($"Overlay manifest is missing: {manifestPath}");
		}
		else
		{
			try
			{
				using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
				if (!manifest.RootElement.TryGetProperty(
						"contractVersion", out var version) ||
					version.GetInt32() != ContractVersion)
				{
					errors.Add(
						$"Overlay manifest has an incompatible contract version: {manifestPath}");
				}
			}
			catch (Exception ex)
			{
				errors.Add($"Overlay manifest could not be read: {ex.Message}");
			}
		}

		var modelsPath = Path.Combine(layout.CompatibilityAddonPath, "models");
		if (!Directory.Exists(modelsPath))
		{
			errors.Add($"Generated model overlay is missing: {modelsPath}");
		}
		else if (!Directory.EnumerateFileSystemEntries(modelsPath).Any())
		{
			errors.Add($"Generated model overlay is empty: {modelsPath}");
		}

		if (!Directory.Exists(remixMountPath))
		{
			errors.Add($"Remix mod mount folder is missing: {remixMountPath}");
		}
		else if (!Directory.EnumerateFileSystemEntries(remixMountPath).Any())
		{
			errors.Add($"Remix mod mount folder is empty: {remixMountPath}");
		}

		if (!File.Exists(mountConfigPath))
		{
			errors.Add($"mount.cfg is missing: {mountConfigPath}");
			return errors;
		}

		try
		{
			var bytes = File.ReadAllBytes(mountConfigPath);
			var content = MountConfigService.Decode(bytes, out _);
			foreach (var entry in BuildMountEntries(layout))
			{
				if (!MountConfigService.TryGetEntryValue(
						content, entry.Key, out var actualValue))
				{
					errors.Add($"mount.cfg entry is missing: {entry.Key}");
					continue;
				}

				if (!PathsEqual(actualValue, entry.Value))
				{
					errors.Add(
						$"mount.cfg entry {entry.Key} points to '{actualValue}' instead of '{entry.Value}'.");
				}
				if (!Directory.Exists(entry.Value))
				{
					errors.Add(
						$"Mounted source folder for {entry.Key} is missing: {entry.Value}");
				}
			}
		}
		catch (Exception ex)
		{
			errors.Add($"mount.cfg could not be validated: {ex.Message}");
		}

		return errors;
	}

	/// <summary>
	/// Garry's Mod draws the Half-Life 2 weapons with view models of its own
	/// (c_*, with separate hands), where Half-Life 2 RTX's Remix mod replaces
	/// Half-Life 2's (v_*). The engine takes a weapon's view model by a name
	/// no script or addon changes, so the overlay gives it the v_ model's files
	/// under the c_ name: the weapon then draws and animates it as its own.
	/// Returns the number of view models given.
	/// </summary>
	public static int LinkViewModels(string overlayModelsPath, string overlayMaterialsPath)
	{
		var weapons = Hl2RtxSoftwareVtx.EnsureRealDirectory(overlayModelsPath, ["weapons"]);
		var linked = ViewModels.Count(name => LinkModelAs(weapons, "v_" + name, "c_" + name));
		if (LinkPhysicsGun(weapons, overlayMaterialsPath))
		{
			linked++;
		}
		return linked;
	}

	// Gives the model `name` (its .mdl and what goes with it) in `folder` the
	// name `alias` as well. False when the folder has no such model.
	private static bool LinkModelAs(string folder, string name, string alias)
	{
		var files = Directory.EnumerateFiles(folder)
			.Where(file => Path.GetFileName(file).StartsWith(name + ".", StringComparison.OrdinalIgnoreCase))
			.ToArray();
		if (!files.Any(file => file.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)))
		{
			return false;
		}
		foreach (var file in files)
		{
			var copy = Path.Combine(folder, alias + Path.GetFileName(file)[name.Length..].ToLowerInvariant());
			File.Delete(copy); // a link itself, not what it names
			var target = new FileInfo(file).ResolveLinkTarget(true)?.FullName;
			if (target != null)
			{
				File.CreateSymbolicLink(copy, target);
			}
			else
			{
				File.Copy(file, copy);
			}
		}
		return true;
	}

	/// <summary>
	/// Garry's Mod's physics gun draws Half-Life 2's gravity gun, which the
	/// Remix mod replaces, in the colour the player chose for it. The model is
	/// the gravity gun's under the physics gun's name (as LinkViewModels) with
	/// a material of its own: the gravity gun's, and the colour in
	/// $remixemissivecolor and $remixtransmittancecolor, which the renderer's
	/// proxy (SourcePT) hands to OpenRemix as the colour of the replacement's
	/// lights and glass. The same texture, so the
	/// mod replaces it as it does the gravity gun. The world model's lit skin
	/// asks for the colour likewise.
	/// </summary>
	private static bool LinkPhysicsGun(string weapons, string overlayMaterialsPath)
	{
		const string model = "c_superphyscannon";
		if (!LinkModelAs(weapons, "v_physcannon", model))
		{
			return false;
		}
		var path = Path.Combine(weapons, model + ".mdl");
		var renamed = WithTextureName(File.ReadAllBytes(path), "v_physcannon_sheet", PhysicsGunMaterial);
		if (renamed == null)
		{
			// Not the model expected: the physics gun keeps Garry's Mod's.
			foreach (var file in Directory.EnumerateFiles(weapons, model + ".*"))
			{
				File.Delete(file);
			}
			return false;
		}
		// The link, so that the model it names is not written to.
		File.Delete(path);
		File.WriteAllBytes(path, renamed);

		WriteMaterial(overlayMaterialsPath, ["models", "weapons", "v_physcannon"], PhysicsGunMaterial, $$"""
			"VertexLitGeneric"
			{
				"$baseTexture" "Models/Weapons/V_physcannon/v_physcannon_sheet"
				"$bumpmap" "Models/Weapons/V_physcannon/v_physcannon_normal"
				"$selfillum" "1"
				"$phong" "1"
				"$phongexponent" "32"
				"$phongboost" "4"
				"$phongfresnelranges" "[.3 0.4 3.5]"
				{{EmissiveColorByPlayer}}
			}

			""");
		WriteMaterial(overlayMaterialsPath, ["models", "weapons", "w_physics"], "w_physics_sheet2", $$"""
			"VertexLitGeneric"
			{
				"$baseTexture" "Models/Weapons/w_physics/w_physics_sheet2"
				"$selfillum" "1"
				{{EmissiveColorByPlayer}}
				Proxies
				{
					PlayerWeaponColor
					{
						resultVar $selfillumtint
					}
				}
			}

			""");
		return true;
	}

	private const string PhysicsGunMaterial = "rtxlauncher_physgun_sheet";

	// The player's weapon colour, for the Remix replacement of what the
	// material is drawn on: the light it emits and its glass (SourcePT reads
	// $remixemissivecolor and $remixtransmittancecolor). One proxy of a kind:
	// of two PlayerWeaponColor proxies, Garry's Mod ran only the last.
	private const string EmissiveColorByPlayer = """
		"$remixemissivecolor" "[0 0 0]"
			"$remixtransmittancecolor" "[0 0 0]"
			Proxies
			{
				PlayerWeaponColor
				{
					resultVar $remixemissivecolor
				}
				Equals
				{
					srcVar1 $remixemissivecolor
					resultVar $remixtransmittancecolor
				}
			}
		""";

	private static void WriteMaterial(string materials, string[] folder, string name, string text)
	{
		var path = Path.Combine(Hl2RtxSoftwareVtx.EnsureRealDirectory(materials, folder), name + ".vmt");
		File.Delete(path); // a link to the game's, which stays as it is
		File.WriteAllText(path, text.ReplaceLineEndings("\n"), new UTF8Encoding(false));
	}

	/// <summary>
	/// The model with its texture (material) `from` named `to`: the name is
	/// added at the end of the file, which nothing else in it addresses. Null
	/// when it is not a model, or has no such texture.
	/// </summary>
	internal static byte[]? WithTextureName(byte[] mdl, string from, string to)
	{
		const int lengthOffset = 76, texturesOffset = 204, textureSize = 64;
		if (mdl.Length < 408 || Encoding.ASCII.GetString(mdl, 0, 4) != "IDST" ||
			BitConverter.ToInt32(mdl, lengthOffset) != mdl.Length)
		{
			return null;
		}
		var count = BitConverter.ToInt32(mdl, texturesOffset);
		var first = BitConverter.ToInt32(mdl, texturesOffset + 4);
		if (count < 0 || first < 0 || (long)first + (long)count * textureSize > mdl.Length)
		{
			return null;
		}
		for (var i = 0; i < count; i++)
		{
			var entry = first + i * textureSize;
			var name = entry + BitConverter.ToInt32(mdl, entry);
			if (name < 0 || name >= mdl.Length)
			{
				return null;
			}
			var end = Array.IndexOf(mdl, (byte)0, name);
			if (end < 0 || !Encoding.ASCII.GetString(mdl, name, end - name)
					.Equals(from, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			var result = new byte[mdl.Length + to.Length + 1];
			mdl.CopyTo(result, 0);
			Encoding.ASCII.GetBytes(to).CopyTo(result, mdl.Length);
			BitConverter.TryWriteBytes(result.AsSpan(entry), mdl.Length - entry);
			BitConverter.TryWriteBytes(result.AsSpan(lengthOffset), result.Length);
			return result;
		}
		return null;
	}

	// The Half-Life 2 weapons' view models (weapons/v_<name>, c_<name>), and
	// the weapons that draw them.
	private static readonly string[] ViewModels =
	[
		"357", "irifle", "bugbait", "crossbow", "crowbar", "grenade", "physcannon", "pistol", "rpg",
		"shotgun", "smg1",
	];

	/// <summary>
	/// Writes the addon's script that leaves out Garry's Mod's separate hands
	/// for the weapons LinkViewModels gave Half-Life 2's view models, which
	/// have hands of their own. A file of its own beside whatever Lua the
	/// addon has.
	/// </summary>
	public static void WriteViewModelScript(string addonPath)
	{
		var path = Path.Combine(addonPath, ViewModelScriptPath);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, ViewModelScript.ReplaceLineEndings("\n"), new UTF8Encoding(false));
	}

	public static void RemoveViewModelScript(string addonPath)
	{
		var path = Path.Combine(addonPath, ViewModelScriptPath);
		if (!File.Exists(path))
		{
			return;
		}
		File.Delete(path);
		// The folders, where the script was all they held.
		for (var folder = Path.GetDirectoryName(path)!;
			!PathsEqual(folder, addonPath) && !Directory.EnumerateFileSystemEntries(folder).Any();
			folder = Path.GetDirectoryName(folder)!)
		{
			Directory.Delete(folder);
		}
	}

	public static readonly string ViewModelScriptPath =
		Path.Combine("lua", "autorun", "client", "rtxlauncher_hl2rtx_viewmodels.lua");

	private const string ViewModelScript = """
		-- Written by RTX Launcher's Half-Life 2 RTX mount, and removed with it.
		-- While that game is mounted, the Half-Life 2 weapons draw Half-Life 2's
		-- view models (the mount's c_ models are its v_ models, which its Remix
		-- mod replaces). Those have hands of their own: the player's are left out.
		local weapons = {
			weapon_357 = "models/weapons/v_357.mdl",
			weapon_ar2 = "models/weapons/v_irifle.mdl",
			weapon_bugbait = "models/weapons/v_bugbait.mdl",
			weapon_crossbow = "models/weapons/v_crossbow.mdl",
			weapon_crowbar = "models/weapons/v_crowbar.mdl",
			weapon_frag = "models/weapons/v_grenade.mdl",
			weapon_physcannon = "models/weapons/v_physcannon.mdl",
			-- With the gravity gun's model (and the player's colour).
			weapon_physgun = "models/weapons/v_physcannon.mdl",
			weapon_pistol = "models/weapons/v_pistol.mdl",
			weapon_rpg = "models/weapons/v_rpg.mdl",
			weapon_shotgun = "models/weapons/v_shotgun.mdl",
			weapon_smg1 = "models/weapons/v_smg1.mdl",
		}
		hook.Add("PreDrawPlayerHands", "rtxlauncher_hl2rtx_viewmodels", function(hands, viewModel, ply, weapon)
			local model = IsValid(weapon) and weapons[weapon:GetClass()]
			-- Only where the mount has that view model.
			if model and file.Exists(model, "GAME") then return true end
		end)

		-- The mod's replacements are keyed by each model's full detail: the
		-- engine's lower levels of detail (r_lod -1 picks them by distance) are
		-- other meshes, which it does not replace. The setting is not saved: it
		-- is the engine's own again the next start without the mount.
		local function fullDetail()
			local lod = GetConVar("r_lod")
			if lod and lod:GetInt() ~= 0 then RunConsoleCommand("r_lod", "0") end
		end
		fullDetail()
		hook.Add("InitPostEntity", "rtxlauncher_hl2rtx_lod", fullDetail)
		cvars.AddChangeCallback("r_lod", function() timer.Simple(0, fullDetail) end, "rtxlauncher_hl2rtx_lod")

		""";

	public static void RemoveGeneratedOverlay(string addonPath)
	{
		RemoveViewModelScript(addonPath);
		foreach (var generatedRoot in GeneratedRoots)
		{
			DeletePath(Path.Combine(addonPath, generatedRoot));
		}
		var manifestPath = Path.Combine(addonPath, ManifestFileName);
		if (File.Exists(manifestPath))
		{
			File.Delete(manifestPath);
		}
	}

	public static IReadOnlyList<string> GeneratedOverlayRoots => GeneratedRoots;

	private static void RequireCustomFile(
		IReadOnlyList<string> customPaths, string folderName,
		params string[] relativeParts)
	{
		var root = customPaths.FirstOrDefault(path =>
			string.Equals(Path.GetFileName(path), folderName,
				StringComparison.OrdinalIgnoreCase));
		var expectedPath = root;
		if (expectedPath != null)
		{
			foreach (var part in relativeParts)
			{
				expectedPath = Path.Combine(expectedPath, part);
			}
		}
		if (expectedPath == null || !File.Exists(expectedPath))
		{
			throw new InvalidOperationException(
				$"Half-Life 2 RTX custom content '{folderName}' is missing or incomplete. Verify the game installation before mounting.");
		}
	}

	private static void BuildMergedDirectory(
		string virtualPath, IReadOnlyList<string> candidates, string destination)
	{
		Directory.CreateDirectory(destination);
		var children = new Dictionary<string, List<FileSystemInfo>>(
			StringComparer.OrdinalIgnoreCase);

		foreach (var candidate in candidates)
		{
			foreach (var childPath in Directory.EnumerateFileSystemEntries(candidate))
			{
				var child = Directory.Exists(childPath)
					? new DirectoryInfo(childPath) as FileSystemInfo
					: new FileInfo(childPath);
				if (!children.TryGetValue(child.Name, out var values))
				{
					values = new List<FileSystemInfo>();
					children.Add(child.Name, values);
				}
				values.Add(child);
			}
		}

		foreach (var childEntry in children.OrderBy(
			entry => entry.Key, StringComparer.OrdinalIgnoreCase))
		{
			var first = childEntry.Value[0];
			var childVirtualPath = virtualPath + "/" + first.Name;
			if (virtualPath.Equals("materials", StringComparison.OrdinalIgnoreCase) &&
				ExcludedMaterialFolders.Contains(first.Name))
			{
				continue;
			}

			var childDestination = Path.Combine(destination, first.Name);
			if (first is FileInfo)
			{
				File.CreateSymbolicLink(childDestination, first.FullName);
				continue;
			}

			var directories = childEntry.Value
				.OfType<DirectoryInfo>()
				.Select(directory => directory.FullName)
				.ToArray();
			if (directories.Length == 1)
			{
				Directory.CreateSymbolicLink(childDestination, directories[0]);
				continue;
			}

			BuildMergedDirectory(
				childVirtualPath, directories, childDestination);
		}
	}

	private static void DeletePath(string path)
	{
		if (!Directory.Exists(path))
		{
			return;
		}

		var attributes = File.GetAttributes(path);
		Directory.Delete(path, (attributes & FileAttributes.ReparsePoint) == 0);
	}

	private static bool PathsEqual(string first, string second)
	{
		try
		{
			return string.Equals(
				Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar),
				Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar),
				StringComparison.OrdinalIgnoreCase);
		}
		catch
		{
			return string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
		}
	}
}
