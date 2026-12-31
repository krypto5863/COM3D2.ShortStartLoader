using HarmonyLib;
using System;
using System.IO;

namespace ShortStartLoader
{
	internal static class GetFilesFix
	{
		// Only optimize simple extension filters on legacy Mono.
		[HarmonyPatch(typeof(Directory), nameof(Directory.GetFiles), typeof(string), typeof(string), typeof(SearchOption))]
		[HarmonyPrefix]
		private static bool Filter(string __0, string __1, SearchOption __2, ref string[] __result)
		{
			if (string.IsNullOrEmpty(__1) || !__1.StartsWith("*.", StringComparison.Ordinal) || __1.Length < 3) return true;
			for (int i = 2; i < __1.Length; i++)
				if (!char.IsLetterOrDigit(__1[i]) && __1[i] != '_') return true;
			string suffix = __1.Substring(1);
			__result = Array.FindAll(Directory.GetFiles(__0, "*", __2), file => file.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
			return false;
		}
	}
}
