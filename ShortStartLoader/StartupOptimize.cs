using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;

namespace ShortStartLoader
{
	public static class StartupOptimize
	{
		// Maid Loader 1.5.x also patches the old SSL prefix by name and looks three
		// instructions past ldstr "parts2". Keep this target for binary compatibility.
		// Only its GameUty hook should run, otherwise custom archives load twice.
		public static bool UpdateFileSystemPath()
		{
			GC.KeepAlive("parts2");
			return true;
		}

		[HarmonyPrefix, HarmonyPatch(typeof(GameUty), nameof(GameUty.UpdateFileSystemPath))]
		private static void SelectSourceBeforeMount()
		{
			// GameUty.Init has constructed its archives, so the actual native DLL is loaded.
			ShortStartLoader.Instance.SelectIndexSource();
		}

		[HarmonyPrefix, HarmonyPatch(typeof(GameUty), nameof(GameUty.UpdateFileSystemPathOld))]
		private static void StartLegacy(out Stopwatch __state) => __state = Stopwatch.StartNew();

		[HarmonyPostfix, HarmonyPatch(typeof(GameUty), nameof(GameUty.UpdateFileSystemPathOld))]
		private static void FinishLegacy(Stopwatch __state)
		{
			if (__state != null && GameUty.IsEnabledCompatibilityMode)
				ShortStartLoader.PluginLogger.LogInfo($"CM3D2 linked archives: {__state.ElapsedMilliseconds} ms");
		}
	}

	[HarmonyPatch(typeof(GameUty), nameof(GameUty.UpdateFileSystemPath))]
	internal static class ParallelMount
	{
		[ThreadStatic] private static MountJob current;

		// Keep the game's ARC loading, import paths, menu assignment and other plugins' hooks.
		// Replace only the construction and setup of m_ModFileSystem in the Mod branch.
		[HarmonyTranspiler]
		private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
		{
			var code = new List<CodeInstruction>(instructions);
			var field = AccessTools.Field(typeof(GameUty), "m_ModFileSystem");
			var constructor = AccessTools.Constructor(typeof(FileSystemWindows));
			var setBase = AccessTools.Method(typeof(FileSystemWindows), nameof(FileSystemWindows.SetBaseDirectory));
			var addFolder = AccessTools.Method(typeof(FileSystemWindows), nameof(FileSystemWindows.AddFolder));
			var start = code.FindIndex(i => i.opcode == OpCodes.Stloc_1);
			var mount = code.FindIndex(i => i.opcode == OpCodes.Newobj && Equals(i.operand, constructor));
			if (field == null || start < 0 || mount <= start || mount + 9 >= code.Count ||
				!code[mount + 1].StoresField(field) || !code[mount + 2].LoadsField(field) ||
				code[mount + 3].opcode != OpCodes.Ldloc_1 || !code[mount + 4].Calls(setBase) ||
				code[mount + 5].opcode != OpCodes.Pop || !code[mount + 6].LoadsField(field) ||
				code[mount + 7].opcode != OpCodes.Ldstr || !Equals(code[mount + 7].operand, "Mod") ||
				!code[mount + 8].Calls(addFolder) || code[mount + 9].opcode != OpCodes.Pop ||
				code.GetRange(mount + 1, 9).Exists(i => i.labels.Count != 0 || i.blocks.Count != 0))
			{
				ShortStartLoader.PluginLogger.LogWarning("Unrecognized Mod mount sequence. Keeping serial startup.");
				return code;
			}

			code[mount].opcode = OpCodes.Ldloc_1;
			code[mount].operand = null;
			code.RemoveRange(mount + 2, 8);
			code.Insert(mount + 1, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ParallelMount), nameof(Finish))));
			code.Insert(start + 1, new CodeInstruction(OpCodes.Ldloc_1));
			code.Insert(start + 2, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ParallelMount), nameof(Begin))));
			return code;
		}

		[HarmonyPrefix]
		private static void Enter(out MountJob __state)
		{
			__state = current;
			current = null;
		}

		private static void Begin(string gamePath)
		{
			if (!Directory.Exists(gamePath + "Mod")) return;
			var job = new MountJob(gamePath);
			try
			{
				job.Start();
				current = job;
			}
			catch (Exception error)
			{
				ShortStartLoader.PluginLogger.LogWarning("Cannot start Mod worker. Mounting on main thread: " + error.Message);
			}
		}

		private static FileSystemWindows Finish(string gamePath)
		{
			var job = current;
			if (job == null)
			{
				// Worker unavailable, or Mod appeared during archive loading.
				job = new MountJob(gamePath);
				current = job;
				job.Load();
			}
			var wait = Stopwatch.StartNew();
			job.Join();
			ShortStartLoader.PluginLogger.LogInfo($"Mod mount main-thread wait: {wait.ElapsedMilliseconds} ms");
			if (job.Error != null) throw new InvalidOperationException("Failed to mount Mod", job.Error);
			if (job.Optimize) FileOpOptimize.Publish(job.FileSystem, job.Index);
			current = null;
			return job.FileSystem;
		}

		[HarmonyFinalizer]
		private static void Exit(MountJob __state)
		{
			// ARC failure or a removed Mod directory can skip Finish altogether.
			var unused = current;
			current = __state;
			if (unused == null) return;
			unused.Join();
			unused.FileSystem?.Dispose();
		}

		private sealed class MountJob
		{
			private readonly string gamePath;
			private readonly bool native = ShortStartLoader.UseNativeIndex;
			internal readonly bool Optimize = ShortStartLoader.OptimizeFiles;
			private Thread worker;
			internal FileSystemWindows FileSystem { get; private set; }
			internal ModIndex Index { get; private set; }
			internal Exception Error { get; private set; }

			internal MountJob(string gamePath) => this.gamePath = gamePath;

			internal void Start()
			{
				worker = new Thread(Load) { IsBackground = true, Name = "ShortStartLoader.Mod" };
				worker.Start();
			}

			internal void Join() => worker?.Join();

			internal void Load()
			{
				try
				{
					FileSystem = new FileSystemWindows();
					FileSystem.SetBaseDirectory(gamePath);
					if (FileSystem.AddFolder("Mod") && Optimize)
						Index = ModIndex.TryBuild(FileSystem, gamePath + "Mod", native);
				}
				catch (Exception error) { Error = error; }
			}
		}
	}
}
