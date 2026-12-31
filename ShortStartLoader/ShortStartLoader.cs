using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace ShortStartLoader
{
	[BepInPlugin("ShortStartLoader", "ShortStartLoader", "1.4.0")]
	[BepInDependency("BepInEx.SybarisLoader.Patcher", BepInDependency.DependencyFlags.SoftDependency)]
	public class ShortStartLoader : BaseUnityPlugin
	{
		public static ShortStartLoader Instance { get; private set; }
		public static ManualLogSource PluginLogger => Instance.Logger;
		public static ConfigEntry<bool> MultiThreadStartup { get; private set; }
		public static ConfigEntry<bool> GetFileFilterFix { get; private set; }
		public static ConfigEntry<bool> FileOpOptimize { get; private set; }

		public enum IndexSource { Auto, Native, Legacy }
		internal static bool UseNativeIndex { get; private set; }
		internal static bool OptimizeFiles { get; private set; }
		private readonly Harmony harmony = new Harmony("ShortStartLoader");
		private IndexSource source;
		private bool applyFilter;
		private bool selected;

		private void Awake()
		{
			Instance = this;
#if COM3D25
			const bool parallelDefault = false;
#else
			const bool parallelDefault = true;
#endif
			MultiThreadStartup = Config.Bind("General", "Multi-thread startup", parallelDefault,
				"Mount Mod in parallel with the game archives. Restart required.");
			GetFileFilterFix = Config.Bind("General", "Fix GetFiles (Restart Required)", false,
				"Legacy Mono wildcard workaround. Disabled when using the native index.");
			FileOpOptimize = Config.Bind("General", "Optimize File Operations", true,
				"Index Mod names by extension and optimize archive menu queries. Restart required.");
			source = Config.Bind("General", "Mod index source", IndexSource.Auto,
				"Auto detects cm3d2-native-2x. Native uses the mounted file list. Legacy scans Mod once. Restart required.").Value;
			OptimizeFiles = FileOpOptimize.Value;
			applyFilter = GetFileFilterFix.Value;
			Logger.LogInfo($"Mod index source: {source}, file optimizations: {OptimizeFiles}, parallel startup: {MultiThreadStartup.Value}");
			if (OptimizeFiles) harmony.PatchAll(typeof(FileOpOptimize));
			if (OptimizeFiles || applyFilter || MultiThreadStartup.Value) harmony.PatchAll(typeof(StartupOptimize));
			if (MultiThreadStartup.Value) harmony.PatchAll(typeof(ParallelMount));
		}

		internal void SelectIndexSource()
		{
			if (selected) return;
			UseNativeIndex = source == IndexSource.Native || (source == IndexSource.Auto && DetectNativeIndex());
			selected = true;
			Logger.LogInfo("Selected Mod index: " + (UseNativeIndex ? "Native" : "Legacy"));
			if (!UseNativeIndex && applyFilter)
			{
				try { harmony.PatchAll(typeof(GetFilesFix)); }
				catch (Exception ex) { Logger.LogWarning("Cannot apply optional GetFiles fix: " + ex.Message); }
			}
		}

		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
		private static extern IntPtr GetModuleHandleW(string name);

		[DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
		private static extern int GetModuleFileNameW(IntPtr module, StringBuilder path, int capacity);

		internal static string LoadedLibraryPath()
		{
			IntPtr module = GetModuleHandleW("cm3d2.dll");
			if (module == IntPtr.Zero) return null;
			var path = new StringBuilder(32768);
			int length = GetModuleFileNameW(module, path, path.Capacity);
			return length > 0 && length < path.Capacity ? path.ToString() : null;
		}

		private bool DetectNativeIndex()
		{
			try
			{
				string path = LoadedLibraryPath();
				if (path == null) throw new IOException("Loaded module path unavailable");
				Logger.LogInfo("Loaded cm3d2.dll: " + path);
				return HasFolderCache(File.ReadAllBytes(path));
			}
			catch (Exception ex)
			{
				Logger.LogWarning("Cannot identify cm3d2.dll, using legacy mode: " + ex.Message);
				return false;
			}
		}

		internal static bool HasFolderCache(byte[] image)
		{
			// Old cache files can outlive the DLL that created them.
			return Contains(image, Encoding.Unicode.GetBytes("cm3d2_folder_")) &&
				Contains(image, Encoding.ASCII.GetBytes("AddFolder.CacheHit"));
		}

		private static bool Contains(byte[] image, byte[] marker)
		{
			int start = 0;
			while ((start = Array.IndexOf(image, marker[0], start)) >= 0 && start <= image.Length - marker.Length)
			{
				int i = 1;
				while (i < marker.Length && image[start + i] == marker[i]) i++;
				if (i == marker.Length) return true;
				start++;
			}
			return false;
		}
	}
}
