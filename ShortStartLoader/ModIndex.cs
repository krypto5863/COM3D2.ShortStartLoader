using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace ShortStartLoader
{
	internal sealed class ModIndex
	{
		private readonly Dictionary<string, List<string>> groups;

		private ModIndex(bool native)
		{
			// DLL_FileSystem_CreateExtensionList compares the requested suffix literally.
			groups = new Dictionary<string, List<string>>(native ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
		}

		internal static bool Supports(string extension)
		{
			return !string.IsNullOrEmpty(extension) && extension != "." &&
				extension.IndexOf('.', 1) < 0 && extension.IndexOf('*') < 0;
		}

		internal string[] Files(string extension)
		{
			if (extension[0] != '.') extension = "." + extension;
			List<string> names;
			return groups.TryGetValue(extension, out names) ? names.ToArray() : new string[0];
		}

		private void Add(string name)
		{
			int dot = name.LastIndexOf('.');
			if (dot < 0) return;
			string extension = name.Substring(dot);
			if (extension[extension.Length - 1] == ' ') extension = extension.TrimEnd(' ');
			List<string> names;
			if (!groups.TryGetValue(extension, out names))
			{
				names = new List<string>();
				groups.Add(extension, names);
			}
			names.Add(name);
		}

		internal static ModIndex TryBuild(FileSystemWindows fileSystem, string modPath, bool native)
		{
			try { return Build(fileSystem, modPath, native); }
			catch (Exception error)
			{
				ShortStartLoader.PluginLogger.LogWarning("Mod index unavailable. Using game queries: " + error);
				return null;
			}
		}

		private static ModIndex Build(FileSystemWindows fileSystem, string modPath, bool native)
		{
			var timer = Stopwatch.StartNew();
			var result = new ModIndex(native);
			int count;
			if (native)
			{
				// AddFolder already validated or rebuilt the directory cache.
				FieldInfo field = typeof(FileSystemWindows).GetField("data_", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
				if (field == null || field.FieldType != typeof(DLLFileSystem.Data))
				{
					ShortStartLoader.PluginLogger.LogWarning("Unknown filesystem layout. Using game queries.");
					return null;
				}
				var data = (DLLFileSystem.Data)field.GetValue(fileSystem);
				if (data.object_pointer == IntPtr.Zero) return null;
				try { count = result.ReadNative(ref data); }
				finally { GC.KeepAlive(fileSystem); }
			}
			else
			{
				string[] files = Directory.GetFiles(modPath, "*", SearchOption.AllDirectories);
				foreach (string path in files) result.Add(Path.GetFileName(path).ToLowerInvariant());
				count = files.Length;
			}
			ShortStartLoader.PluginLogger.LogInfo($"Mod index ({(native ? "native" : "legacy")}): {count} names in {timer.ElapsedMilliseconds} ms");
			return result;
		}

		private int ReadNative(ref DLLFileSystem.Data data)
		{
			// DllBase.tmp_buff is shared with main-thread FileSystemArchive queries.
			var list = new DLLFileSystem.ListData();
			var bytes = new byte[8192];
			var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
			try
			{
				IntPtr buffer = pinned.AddrOfPinnedObject();
				DLLFileSystem.CreateList(ref data, string.Empty, AFileSystemBase.ListType.AllFile, ref list);
				try
				{
					for (int i = 0; i < list.size; i++)
					{
						int count = DLLFileSystem.AtList(ref list, i, buffer, bytes.Length);
						if (count <= 0 || count >= bytes.Length - 1) throw new InvalidDataException("Invalid native file name length");
						Add(Encoding.UTF8.GetString(bytes, 0, count));
					}
					return list.size;
				}
				finally { DLLFileSystem.DeleteList(ref list); }
			}
			finally { pinned.Free(); }
		}
	}
}
