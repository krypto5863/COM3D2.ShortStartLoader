using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using BepInEx;
using HarmonyLib;

namespace ShortStartLoader
{
	public static class FileOpOptimize
	{
		public static readonly string Com3d2Path = Paths.GameRootPath;
		public static readonly string ModPath = Path.Combine(Com3d2Path, "Mod");
		private static readonly object Gate = new object();
		private static WeakReference owner;
		private static ModIndex index;

		internal static void Publish(FileSystemWindows fileSystem, ModIndex result)
		{
			lock (Gate)
			{
				owner = new WeakReference(fileSystem);
				index = result;
			}
		}

		[HarmonyPrefix, HarmonyPatch(typeof(FileSystemWindows), nameof(FileSystemWindows.AddFolder))]
		private static void StartFolder(string __0, out Stopwatch __state)
		{
			__state = string.Equals(__0, "Mod", StringComparison.OrdinalIgnoreCase) ? Stopwatch.StartNew() : null;
		}

		[HarmonyPostfix, HarmonyPatch(typeof(FileSystemWindows), nameof(FileSystemWindows.AddFolder))]
		private static void FolderAdded(FileSystemWindows __instance, bool __result, Stopwatch __state)
		{
			if (__result) Invalidate(__instance, __state != null);
			if (__state == null) return;
			ShortStartLoader.PluginLogger.LogInfo($"Mod AddFolder: {__state.ElapsedMilliseconds} ms, success: {__result}");
			if (!__result || ShortStartLoader.UseNativeIndex) return;
			__instance.AddAutoPathForAllFolder(true);
			while (!__instance.IsFinishedAddAutoPathJob(true)) Thread.Sleep(1);
			__instance.ReleaseAddAutoPathJob();
			ShortStartLoader.PluginLogger.LogInfo($"Mod with legacy auto paths: {__state.ElapsedMilliseconds} ms");
		}

		[HarmonyPostfix, HarmonyPatch(typeof(FileSystemWindows), nameof(FileSystemWindows.SetBaseDirectory))]
		private static void BaseChanged(FileSystemWindows __instance) => Invalidate(__instance);

		[HarmonyPostfix, HarmonyPatch(typeof(FileSystemWindows), nameof(FileSystemWindows.AddAutoPath))]
		private static void PathAdded(FileSystemWindows __instance) => Invalidate(__instance);

		[HarmonyPostfix, HarmonyPatch(typeof(FileSystemWindows), nameof(FileSystemWindows.AddAutoPathForAllFolder))]
		private static void PathsAdded(FileSystemWindows __instance) => Invalidate(__instance);

		private static void Invalidate(FileSystemWindows fileSystem, bool modRemounted = false)
		{
			lock (Gate)
			{
				if (!ReferenceEquals(owner?.Target, fileSystem)) return;
				index = null;
				// A disk scan of Mod cannot represent additional mount points. In legacy
				// mode keep using game queries for this instance after such a change.
				if (ShortStartLoader.UseNativeIndex || modRemounted) owner = null;
			}
		}

		[HarmonyPatch(typeof(FileSystemWindows), nameof(FileSystemWindows.GetFileListAtExtension))]
		[HarmonyPrefix]
		private static bool WindowsFiles(FileSystemWindows __instance, string __0, ref string[] __result)
		{
			if (!ReferenceEquals(__instance, GameUty.FileSystemMod) || !ModIndex.Supports(__0)) return true;
			lock (Gate)
			{
				if (!ReferenceEquals(__instance, GameUty.FileSystemMod)) return true;
				if (!ReferenceEquals(owner?.Target, __instance))
					Publish(__instance, ModIndex.TryBuild(__instance, ModPath, ShortStartLoader.UseNativeIndex));
				// A failed build stays on game queries until the filesystem changes.
				if (index == null) return true;
				var timer = Stopwatch.StartNew();
				__result = index.Files(__0);
				if (__0 == ".menu") ShortStartLoader.PluginLogger.LogInfo($"Mod .menu: {__result.Length} files in {timer.ElapsedMilliseconds} ms");
				return false;
			}
		}

		[HarmonyPatch(typeof(FileSystemArchive), nameof(FileSystemArchive.GetFileListAtExtension))]
		[HarmonyPrefix]
		private static bool ArchiveFiles(FileSystemArchive __instance, string __0, ref string[] __result)
		{
			if (__0 != ".menu" || !ReferenceEquals(__instance, GameUty.FileSystem)) return true;
			__result = __instance.GetList("menu", AFileSystemBase.ListType.AllFile)
				.Concat(__instance.GetList("parts", AFileSystemBase.ListType.AllFile))
				.Where(file => file.EndsWith(".menu", StringComparison.OrdinalIgnoreCase)).ToArray();
			return false;
		}
	}
}
