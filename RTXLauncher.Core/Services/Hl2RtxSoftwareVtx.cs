using System.Buffers.Binary;
using System.Text;

namespace RTXLauncher.Core.Services;

/// <summary>
/// Half-Life 2 RTX runs at mat_dxlevel 70, where the engine draws a model from
/// its .sw.vtx file. Garry's Mod draws from .dx90.vtx: the same triangles, but
/// often in another index order, which changes the geometry hash the Remix mod
/// keys its mesh replacements by. The mount overlay therefore gives Garry's Mod
/// the .sw.vtx data under the .dx90.vtx name, for the models where the two
/// differ, with its skinned strip groups made hardware skinned (HardwareSkinned).
/// </summary>
public static class Hl2RtxSoftwareVtx
{
	public const string HardwareSuffix = ".dx90.vtx";
	public const string SoftwareSuffix = ".sw.vtx";

	// The bone matrices a shader-skinned strip can use (a .dx90.vtx file's
	// maxBonesPerStrip).
	private const int MaxHardwareBones = 53;
	private const int HeaderSize = 36;

	// A model's files beside its .dx90.vtx.
	private static readonly string[] WholeModel = [".mdl", ".vvd", ".phy", ".ani"];

	/// <summary>The checksum a .vtx file shares with its .mdl.</summary>
	public static int VtxChecksum(ReadOnlySpan<byte> vtx) =>
		vtx.Length >= HeaderSize ? BinaryPrimitives.ReadInt32LittleEndian(vtx[16..]) : 0;

	/// <summary>The checksum of a .mdl file.</summary>
	public static int MdlChecksum(ReadOnlySpan<byte> mdl) =>
		mdl.Length >= 12 ? BinaryPrimitives.ReadInt32LittleEndian(mdl[8..]) : 0;

	/// <summary>
	/// Whether a .sw.vtx file should stand in for its .dx90.vtx: for the same
	/// model and different past the header.
	/// </summary>
	public static bool ShouldReplace(ReadOnlySpan<byte> software, ReadOnlySpan<byte> hardware)
	{
		if (software.Length < HeaderSize || hardware.Length < HeaderSize ||
			VtxChecksum(software) != VtxChecksum(hardware))
		{
			return false;
		}
		return !software[HeaderSize..].SequenceEqual(hardware[HeaderSize..]);
	}

	/// <summary>The number of bones of a .mdl file (studiohdr_t::numbones), or -1.</summary>
	public static int ModelBones(ReadOnlySpan<byte> mdl) =>
		mdl.Length >= 160 ? BinaryPrimitives.ReadInt32LittleEndian(mdl[156..]) : -1;

	/// <summary>
	/// A .sw.vtx file's data as Garry's Mod can draw it from a .dx90.vtx file
	/// with the skinning left to the GPU, or null when it cannot.
	///
	/// A skinned model's .sw.vtx strip groups are not marked for hardware
	/// skinning and name no bones to load: the engine would skin them on the
	/// CPU, and vertices that move every frame have no stable geometry hash.
	/// So each such group is marked hardware skinned, its vertices renumbered
	/// from the model's bones to a palette of the bones the group uses (the
	/// shaders index 53), and its strips made to load that palette. A group
	/// that uses more bones cannot be drawn so: the model keeps its .dx90.vtx.
	///
	/// A flexed group (a face) is marked delta flexed as well, as Garry's
	/// Mod's own models are: its flexes then reach the shader as a stream of
	/// deltas. Without the mark the engine flexes the vertices itself and
	/// binds every one of them to the palette's first matrix (it expects such
	/// a group to have one bone): Barney's face followed his neck, off his head.
	///
	/// A Remix mod's skinned replacement indexes the model's own bones, as the
	/// .sw.vtx vertices did. For the renderer to hand it those (SourcePT's
	/// onLoadBoneMatrix), a strip first loads every bone of the model in
	/// order into matrix 1, after loading bone 0 there three times as a mark;
	/// the palette's loads follow and leave the matrices as the vertices
	/// index them, so the model draws the same with any renderer.
	/// OptimizedModel layout (packed): FileHeader 36, BodyPart 8, Model 8,
	/// ModelLOD 12, Mesh 9, StripGroup 25, Strip 27, Vertex 9 (three weight
	/// indices, bone count, mesh vertex, three bones), BoneStateChange 8
	/// (matrix, bone).
	/// </summary>
	public static byte[]? HardwareSkinned(ReadOnlySpan<byte> software, int modelBones)
	{
		const byte flexedFlag = 0x01, hardwareSkinnedFlag = 0x02, deltaFlexedFlag = 0x04;
		const int modelBoneMatrix = 1, modelBoneMark = 3;
		try
		{
			var groups = new List<int>();
			int bodyParts = Int(software, 28), bodyPartOffset = Int(software, 32);
			for (var b = 0; b < bodyParts; b++)
			{
				var bodyPart = bodyPartOffset + b * 8;
				int models = Int(software, bodyPart);
				for (var m = 0; m < models; m++)
				{
					var model = bodyPart + Int(software, bodyPart + 4) + m * 8;
					int lods = Int(software, model);
					for (var l = 0; l < lods; l++)
					{
						var lod = model + Int(software, model + 4) + l * 12;
						int meshes = Int(software, lod);
						for (var s = 0; s < meshes; s++)
						{
							var mesh = lod + Int(software, lod + 4) + s * 9;
							int count = Int(software, mesh);
							for (var g = 0; g < count; g++)
							{
								var group = mesh + Int(software, mesh + 4) + g * 25;
								if ((software[group + 24] & hardwareSkinnedFlag) == 0)
								{
									groups.Add(group);
								}
							}
						}
					}
				}
			}
			if (groups.Count == 0)
			{
				return software.ToArray();
			}
			if (modelBones is < 1 or > 256)
			{
				return null;
			}

			var result = new MemoryStream();
			result.Write(software);
			var head = software.ToArray();
			foreach (var group in groups)
			{
				int vertices = Int(software, group), vertexOffset = Int(software, group + 4);
				var palette = new SortedSet<byte>();
				for (var v = 0; v < vertices; v++)
				{
					var vertex = group + vertexOffset + v * 9;
					for (var j = 0; j < Math.Min((int)software[vertex + 3], 3); j++)
					{
						palette.Add(software[vertex + 6 + j]);
					}
				}
				if (palette.Count == 0)
				{
					palette.Add(0);
				}
				if (palette.Count > MaxHardwareBones || palette.Max >= modelBones)
				{
					return null;
				}
				var index = new byte[256];
				var next = (byte)0;
				foreach (var bone in palette)
				{
					index[bone] = next++;
				}
				for (var v = 0; v < vertices; v++)
				{
					var vertex = group + vertexOffset + v * 9;
					for (var j = 0; j < 3; j++)
					{
						head[vertex + 6 + j] = j < software[vertex + 3] ? index[software[vertex + 6 + j]] : (byte)0;
					}
				}
				head[group + 24] |= hardwareSkinnedFlag;
				if ((head[group + 24] & flexedFlag) != 0)
				{
					head[group + 24] |= deltaFlexedFlag;
				}

				// The group's strips share one list of loads, after the file's
				// data, which each names by its offset from itself.
				var loads = (int)result.Length;
				var loadCount = 0;
				void Load(int matrix, int bone)
				{
					Span<byte> load = stackalloc byte[8];
					BinaryPrimitives.WriteInt32LittleEndian(load, matrix);
					BinaryPrimitives.WriteInt32LittleEndian(load[4..], bone);
					result.Write(load);
					loadCount++;
				}
				for (var i = 0; i < modelBoneMark; i++)
				{
					Load(modelBoneMatrix, 0);
				}
				for (var bone = 0; bone < modelBones; bone++)
				{
					Load(modelBoneMatrix, bone);
				}
				foreach (var bone in palette)
				{
					Load(index[bone], bone);
				}
				int strips = Int(software, group + 16), stripOffset = Int(software, group + 20);
				for (var t = 0; t < strips; t++)
				{
					var strip = group + stripOffset + t * 27;
					BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(strip + 19), loadCount);
					BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(strip + 23), loads - strip);
				}
			}
			BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(8), MaxHardwareBones);
			var bytes = result.ToArray();
			head.CopyTo(bytes, 0);
			return bytes;
		}
		catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException)
		{
			return null;
		}
	}

	/// <summary>
	/// Writes the .sw.vtx files of a VPK's models into the overlay's models
	/// folder under their .dx90.vtx names (as HardwareSkinned gives them), where
	/// ShouldReplace holds. A model
	/// the overlay already has (a loose Half-Life 2 RTX model) is left alone.
	/// Garry's Mod has builds of its own of some models (zombies, headcrabs,
	/// antlions...), which outrank a mounted game's and whose .mdl the engine
	/// would reject this .vtx for: such a model is written whole (WholeModel),
	/// as a loose Half-Life 2 RTX model is linked whole.
	/// Returns the number of .vtx files written.
	/// </summary>
	public static int ExtractFromVpk(
		string vpkDirectoryPath, string gmodPath, string overlayModelsPath)
	{
		var source = VpkDirectory.Open(vpkDirectoryPath);
		var gmod = new[] { "garrysmod", "sourceengine" }
			.Select(folder => Path.Combine(gmodPath, folder))
			.Where(Directory.Exists)
			.SelectMany(folder => Directory.GetFiles(folder, "*_dir.vpk"))
			.Select(VpkDirectory.Open)
			.ToArray();
		var gmodLoose = Path.Combine(gmodPath, "garrysmod");
		var written = 0;
		foreach (var name in source.Names.Where(name =>
			name.StartsWith("models/", StringComparison.Ordinal) &&
			name.EndsWith(SoftwareSuffix, StringComparison.Ordinal)).ToArray())
		{
			var stem = name[..^SoftwareSuffix.Length];
			if (!source.Contains(stem + HardwareSuffix) || !source.Contains(stem + ".mdl"))
			{
				continue;
			}

			var software = source.Read(name);
			if (!ShouldReplace(software, source.Read(stem + HardwareSuffix)))
			{
				continue;
			}
			var mdl = source.Read(stem + ".mdl");
			var drawable = MdlChecksum(mdl) == VtxChecksum(software)
				? HardwareSkinned(software, ModelBones(mdl))
				: null;
			if (drawable == null)
			{
				continue;
			}
			var checksum = VtxChecksum(software);
			var whole = gmod.Any(vpk => vpk.Contains(stem + ".mdl") &&
				MdlChecksum(vpk.Read(stem + ".mdl")) != checksum);
			var looseMdl = Path.Combine(gmodLoose, stem + ".mdl");
			if (File.Exists(looseMdl) && MdlChecksum(File.ReadAllBytes(looseMdl)) != checksum)
			{
				continue;
			}

			var parts = stem["models/".Length..].Split('/');
			var directory = EnsureRealDirectory(overlayModelsPath, parts[..^1]);
			var fileStem = parts[^1];
			if (FindChild(directory, fileStem + ".mdl") != null ||
				FindChild(directory, fileStem + HardwareSuffix) != null)
			{
				continue;
			}
			File.WriteAllBytes(Path.Combine(directory, fileStem + HardwareSuffix), drawable);
			if (whole)
			{
				foreach (var extension in WholeModel.Where(extension => source.Contains(stem + extension)))
				{
					// Never through a link into the mounted game.
					File.Delete(Path.Combine(directory, fileStem + extension));
					File.WriteAllBytes(Path.Combine(directory, fileStem + extension), source.Read(stem + extension));
				}
			}
			written++;
		}
		return written;
	}

	/// <summary>
	/// Points the overlay's .dx90.vtx links at the .sw.vtx beside their target
	/// (or replaces them by a file, where HardwareSkinned changes its data),
	/// for the loose models of the given models folders where ShouldReplace
	/// holds and the overlay's link is that folder's file (another source may
	/// have won the model). Returns the number of links changed.
	/// </summary>
	public static int LinkLooseFiles(
		IEnumerable<string> sourceModelsPaths, string overlayModelsPath)
	{
		var changed = 0;
		foreach (var sourceRoot in sourceModelsPaths.Where(Directory.Exists))
		{
			foreach (var softwarePath in Directory.EnumerateFiles(
				sourceRoot, "*" + SoftwareSuffix, SearchOption.AllDirectories))
			{
				var hardwarePath = softwarePath[..^SoftwareSuffix.Length] + HardwareSuffix;
				var mdlPath = softwarePath[..^SoftwareSuffix.Length] + ".mdl";
				if (!File.Exists(hardwarePath) || !File.Exists(mdlPath))
				{
					continue;
				}
				var software = File.ReadAllBytes(softwarePath);
				if (!ShouldReplace(software, File.ReadAllBytes(hardwarePath)))
				{
					continue;
				}
				var drawable = HardwareSkinned(software, ModelBones(File.ReadAllBytes(mdlPath)));
				if (drawable == null)
				{
					continue;
				}

				var relative = Path.GetRelativePath(sourceRoot, hardwarePath)
					.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
				var directory = EnsureRealDirectory(overlayModelsPath, relative[..^1]);
				var link = FindChild(directory, relative[^1]);
				if (link == null)
				{
					continue;
				}
				var target = new FileInfo(link).ResolveLinkTarget(true)?.FullName;
				if (target == null || !string.Equals(
						Path.GetFullPath(target), Path.GetFullPath(hardwarePath),
						StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				File.Delete(link);
				if (drawable.AsSpan().SequenceEqual(software))
				{
					File.CreateSymbolicLink(link, softwarePath);
				}
				else
				{
					File.WriteAllBytes(link, drawable);
				}
				changed++;
			}
		}
		return changed;
	}

	/// <summary>
	/// The folder at root/parts, made of real directories: a directory symlink
	/// on the way (the overlay links a folder only one source has) becomes a
	/// directory of links to that folder's entries, so a file written here does
	/// not land in the game it points at.
	/// </summary>
	internal static string EnsureRealDirectory(string root, IReadOnlyList<string> parts)
	{
		Directory.CreateDirectory(root);
		var current = root;
		foreach (var part in parts)
		{
			var next = FindChild(current, part) ?? Path.Combine(current, part);
			var info = new DirectoryInfo(next);
			if (!info.Exists)
			{
				Directory.CreateDirectory(next);
			}
			else if (info.LinkTarget != null)
			{
				var target = info.ResolveLinkTarget(true)?.FullName ?? info.LinkTarget;
				Directory.Delete(next, false);
				Directory.CreateDirectory(next);
				foreach (var entry in Directory.EnumerateFileSystemEntries(target))
				{
					var link = Path.Combine(next, Path.GetFileName(entry));
					if (Directory.Exists(entry))
					{
						Directory.CreateSymbolicLink(link, entry);
					}
					else
					{
						File.CreateSymbolicLink(link, entry);
					}
				}
			}
			current = next;
		}
		return current;
	}

	// VPK names are lower case; loose files need not be, and Linux tells them apart.
	internal static string? FindChild(string directory, string name) =>
		Directory.EnumerateFileSystemEntries(directory)
			.FirstOrDefault(entry => string.Equals(
				Path.GetFileName(entry), name, StringComparison.OrdinalIgnoreCase));

	private static int Int(ReadOnlySpan<byte> data, int offset) =>
		BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4));

	/// <summary>The file table of a VPK (versions 1 and 2), read from its _dir file.</summary>
	public sealed class VpkDirectory
	{
		private readonly record struct Entry(ushort Archive, uint Offset, uint Length, int PreloadOffset, ushort PreloadLength);

		private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
		private readonly byte[] _directory;
		private readonly string _archivePrefix;
		private readonly int _dataOffset;

		private VpkDirectory(string path, byte[] directory)
		{
			_directory = directory;
			_archivePrefix = path.EndsWith("_dir.vpk", StringComparison.OrdinalIgnoreCase)
				? path[..^"dir.vpk".Length]
				: path;
			if (directory.Length < 12 || BitConverter.ToUInt32(directory, 0) != 0x55aa1234)
			{
				throw new InvalidDataException($"Not a VPK directory file: {path}");
			}
			var version = BitConverter.ToUInt32(directory, 4);
			var treeSize = BitConverter.ToInt32(directory, 8);
			var headerSize = version == 1 ? 12 : 28;
			_dataOffset = headerSize + treeSize;

			var position = headerSize;
			while (true)
			{
				var extension = ReadString(ref position);
				if (extension.Length == 0) break;
				while (true)
				{
					var folder = ReadString(ref position);
					if (folder.Length == 0) break;
					while (true)
					{
						var file = ReadString(ref position);
						if (file.Length == 0) break;
						var preload = BitConverter.ToUInt16(directory, position + 4);
						var entry = new Entry(
							BitConverter.ToUInt16(directory, position + 6),
							BitConverter.ToUInt32(directory, position + 8),
							BitConverter.ToUInt32(directory, position + 12),
							position + 18, preload);
						position += 18 + preload;
						var name = (folder == " " ? "" : folder + "/") + file + "." + extension;
						_entries[name.ToLowerInvariant()] = entry;
					}
				}
			}
		}

		public static VpkDirectory Open(string path) => new(path, File.ReadAllBytes(path));

		public IEnumerable<string> Names => _entries.Keys;

		public bool Contains(string name) => _entries.ContainsKey(name);

		public byte[] Read(string name)
		{
			var entry = _entries[name];
			var result = new byte[entry.PreloadLength + entry.Length];
			Array.Copy(_directory, entry.PreloadOffset, result, 0, entry.PreloadLength);
			if (entry.Length == 0)
			{
				return result;
			}
			if (entry.Archive == 0x7fff)
			{
				Array.Copy(_directory, _dataOffset + entry.Offset, result, entry.PreloadLength, entry.Length);
				return result;
			}
			using var archive = File.OpenRead($"{_archivePrefix}{entry.Archive:000}.vpk");
			archive.Seek(entry.Offset, SeekOrigin.Begin);
			archive.ReadExactly(result, entry.PreloadLength, (int)entry.Length);
			return result;
		}

		private string ReadString(ref int position)
		{
			var end = Array.IndexOf(_directory, (byte)0, position);
			if (end < 0)
			{
				throw new InvalidDataException("Truncated VPK directory.");
			}
			var value = Encoding.Latin1.GetString(_directory, position, end - position);
			position = end + 1;
			return value;
		}
	}
}
