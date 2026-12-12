using System.Text;
using System.Text.RegularExpressions;

namespace RTXLauncher.Core.Services;

/// <summary>
/// Half-Life 2 RTX runs at mat_dxlevel 70, where a material takes the values
/// of its blocks for old hardware ("&lt;dx90" and the like, or its shader's
/// DirectX 6 and 7 fallback). Some of those name another $basetexture than
/// Garry's Mod draws with (the Combine soldier's sheet), and the Remix mod
/// keys its replacements by the texture Half-Life 2 RTX drew. The mount
/// overlay therefore carries such materials as that game resolves them.
/// </summary>
public static partial class Hl2RtxLegacyMaterials
{
	private const int DxLevel = 70;

	/// <summary>
	/// Writes the VPK's materials that resolve to another $basetexture at
	/// Half-Life 2 RTX's DirectX level into the overlay's materials folder,
	/// unless the overlay already has the material (a loose Half-Life 2 RTX
	/// one). Returns the number of files written.
	/// </summary>
	public static int ExtractFromVpk(string vpkDirectoryPath, string overlayMaterialsPath)
	{
		var source = Hl2RtxSoftwareVtx.VpkDirectory.Open(vpkDirectoryPath);
		var written = 0;
		foreach (var name in source.Names.Where(name =>
			name.StartsWith("materials/", StringComparison.Ordinal) &&
			name.EndsWith(".vmt", StringComparison.Ordinal)).ToArray())
		{
			var text = Encoding.Latin1.GetString(source.Read(name));
			if (!text.Contains("dx", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			var resolved = Resolve(text);
			if (resolved == null)
			{
				continue;
			}

			var parts = name["materials/".Length..].Split('/');
			var directory = Hl2RtxSoftwareVtx.EnsureRealDirectory(overlayMaterialsPath, parts[..^1]);
			if (Hl2RtxSoftwareVtx.FindChild(directory, parts[^1]) != null)
			{
				continue;
			}
			File.WriteAllText(Path.Combine(directory, parts[^1]), resolved, Encoding.Latin1);
			written++;
		}
		return written;
	}

	/// <summary>
	/// The physics gun's own textures: Garry's Mod's, kept (the overlay draws
	/// the gravity gun in its place with them, Hl2RtxMountService).
	/// </summary>
	private static readonly string[] KeptGameTextures =
	{
		"materials/models/weapons/v_physcannon/v_superphyscannon_sheet.vtf",
		"materials/models/weapons/w_physics/w_physics_sheet2.vtf"
	};

	/// <summary>
	/// Garry's Mod ships its own versions of some Half-Life 2 model and decal
	/// textures (the classic zombie's body, blood decals, citizens' faces) in
	/// its packages, which outrank the mounted game's. The mod's replacements
	/// are keyed by the texture Half-Life 2 RTX draws, so the overlay carries
	/// Half-Life 2 RTX's version of each texture that differs, unless it
	/// already has one. Returns the number of files written.
	/// </summary>
	public static int ExtractOverriddenTextures(
		string hl2TexturesVpkPath, string gmodPath, string overlayMaterialsPath)
	{
		var gamePackages = Path.Combine(gmodPath, "garrysmod");
		if (!File.Exists(hl2TexturesVpkPath) || !Directory.Exists(gamePackages))
		{
			return 0;
		}
		var source = Hl2RtxSoftwareVtx.VpkDirectory.Open(hl2TexturesVpkPath);
		var sourceNames = source.Names.ToHashSet(StringComparer.Ordinal);
		var written = 0;
		foreach (var packagePath in Directory.GetFiles(gamePackages, "*_dir.vpk"))
		{
			var package = Hl2RtxSoftwareVtx.VpkDirectory.Open(packagePath);
			foreach (var name in package.Names.Where(name =>
				(name.StartsWith("materials/models/", StringComparison.Ordinal) ||
				 name.StartsWith("materials/decals/", StringComparison.Ordinal)) &&
				name.EndsWith(".vtf", StringComparison.Ordinal)).ToArray())
			{
				if (!sourceNames.Contains(name) || KeptGameTextures.Contains(name))
				{
					continue;
				}
				var wanted = source.Read(name);
				if (wanted.AsSpan().SequenceEqual(package.Read(name)))
				{
					continue;
				}
				var parts = name["materials/".Length..].Split('/');
				var directory = Hl2RtxSoftwareVtx.EnsureRealDirectory(overlayMaterialsPath, parts[..^1]);
				if (Hl2RtxSoftwareVtx.FindChild(directory, parts[^1]) != null)
				{
					continue;
				}
				File.WriteAllBytes(Path.Combine(directory, parts[^1]), wanted);
				written++;
			}
		}
		return written;
	}

	/// <summary>
	/// The material as DirectX level 70 resolves it, when that changes its
	/// $basetexture; null otherwise (and for text that is not a material).
	/// </summary>
	public static string? Resolve(string vmt)
	{
		var position = 0;
		var shader = Token(vmt, ref position);
		if (shader == null || Token(vmt, ref position) != "{")
		{
			return null;
		}
		var root = Block(vmt, ref position);
		if (root == null)
		{
			return null;
		}

		var before = BaseTexture(root);
		var changed = false;
		foreach (var entry in root.ToArray())
		{
			if (entry.Children == null)
			{
				continue;
			}
			var level = LevelCondition().Match(entry.Key);
			bool applies;
			if (level.Success)
			{
				var bound = int.Parse(level.Groups[2].Value);
				applies = level.Groups[1].Value switch
				{
					"<" => DxLevel < bound,
					"<=" => DxLevel <= bound,
					">" => DxLevel > bound,
					_ => DxLevel >= bound,
				};
			}
			else if (entry.Key.Equals(shader + "_dx6", StringComparison.OrdinalIgnoreCase) ||
				entry.Key.Equals(shader + "_dx7", StringComparison.OrdinalIgnoreCase))
			{
				applies = true;
			}
			else
			{
				continue;
			}

			root.Remove(entry);
			changed = true;
			if (!applies)
			{
				continue;
			}
			foreach (var child in entry.Children)
			{
				root.RemoveAll(existing =>
					existing.Key.Equals(child.Key, StringComparison.OrdinalIgnoreCase));
				root.Add(child);
			}
		}
		if (!changed || string.Equals(before, BaseTexture(root), StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}

		var text = new StringBuilder();
		text.Append('"').Append(shader).Append("\"\n{\n");
		Write(text, root, 1);
		text.Append("}\n");
		return text.ToString();
	}

	private sealed record Entry(string Key, string? Value, List<Entry>? Children);

	[GeneratedRegex(@"^(<=|>=|<|>)dx(\d+)", RegexOptions.IgnoreCase)]
	private static partial Regex LevelCondition();

	private static string? BaseTexture(List<Entry> root) =>
		root.LastOrDefault(entry => entry.Value != null &&
			entry.Key.Equals("$basetexture", StringComparison.OrdinalIgnoreCase))
			?.Value?.Replace('\\', '/').Trim();

	private static void Write(StringBuilder text, List<Entry> entries, int depth)
	{
		var indent = new string('\t', depth);
		foreach (var entry in entries)
		{
			text.Append(indent).Append('"').Append(entry.Key).Append('"');
			if (entry.Children == null)
			{
				text.Append(" \"").Append(entry.Value).Append("\"\n");
				continue;
			}
			text.Append('\n').Append(indent).Append("{\n");
			Write(text, entry.Children, depth + 1);
			text.Append(indent).Append("}\n");
		}
	}

	// The entries of a block whose "{" was read, through its "}".
	private static List<Entry>? Block(string text, ref int position)
	{
		var entries = new List<Entry>();
		while (true)
		{
			var key = Token(text, ref position);
			if (key == null)
			{
				return null;
			}
			if (key == "}")
			{
				return entries;
			}
			var value = Token(text, ref position);
			if (value == null || value == "}")
			{
				return null;
			}
			if (value == "{")
			{
				var children = Block(text, ref position);
				if (children == null)
				{
					return null;
				}
				entries.Add(new Entry(key, null, children));
			}
			else
			{
				entries.Add(new Entry(key, value, null));
			}
		}
	}

	// The next KeyValues token: a brace, a quoted string's contents or a bare word.
	private static string? Token(string text, ref int position)
	{
		while (position < text.Length)
		{
			if (char.IsWhiteSpace(text[position]))
			{
				position++;
			}
			else if (text[position] == '/' && position + 1 < text.Length && text[position + 1] == '/')
			{
				while (position < text.Length && text[position] != '\n')
				{
					position++;
				}
			}
			else
			{
				break;
			}
		}
		if (position >= text.Length)
		{
			return null;
		}
		if (text[position] is '{' or '}')
		{
			return text[position++].ToString();
		}
		int start;
		if (text[position] == '"')
		{
			start = ++position;
			while (position < text.Length && text[position] != '"')
			{
				position++;
			}
			var quoted = text[start..position];
			position = Math.Min(position + 1, text.Length);
			// A quoted brace is a value, not structure.
			return quoted is "{" or "}" ? quoted + " " : quoted;
		}
		start = position;
		while (position < text.Length && !char.IsWhiteSpace(text[position]) &&
			text[position] is not ('{' or '}' or '"'))
		{
			position++;
		}
		return text[start..position];
	}
}
