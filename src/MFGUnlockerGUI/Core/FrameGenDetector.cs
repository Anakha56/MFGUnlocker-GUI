using System;
using System.Collections.Generic;
using System.IO;

namespace MFGUnlockerGUI.Core
{
    public static class FrameGenDetector
    {
        private static readonly string[] Names = { "nvngx_dlssg.dll", "sl.dlss_g.dll", "sl.interposer.dll" };

        /// <summary>
        /// Files XeMFG standalone can take its inputs from: DLSS (or DLSS FG), XeSS, or FSR 3.1+ upscaling
        /// (dashdogy's docs/xemfg.md). FSR 2 / 3.0 are built into the game and can't be read, so they aren't listed.
        /// </summary>
        private static readonly string[] UpscalerNames =
        {
            "nvngx_dlss.dll", "nvngx_dlssg.dll", "libxess.dll", "amd_fidelityfx_dx12.dll", "amd_fidelityfx_vk.dll",
            "amd_fidelityfx_upscaler_dx12.dll", "amd_fidelityfx_loader_dx12.dll"
        };

        /// <summary>Relative paths of DLSS frame generation files, at any depth.</summary>
        public static IReadOnlyList<string> Find(string gameRoot)
        {
            return FindNamed(gameRoot, Names);
        }

        /// <summary>Relative paths of upscaler files XeMFG can use, at any depth.</summary>
        public static IReadOnlyList<string> FindUpscalers(string gameRoot)
        {
            return FindNamed(gameRoot, UpscalerNames);
        }

        private static IReadOnlyList<string> FindNamed(string gameRoot, string[] names)
        {
            var found = new List<string>();
            foreach (var e in FsWalk.Entries(gameRoot))
            {
                if (e.Value) continue;
                var name = Path.GetFileName(e.Key);
                foreach (var n in names)
                    if (string.Equals(name, n, StringComparison.OrdinalIgnoreCase)) { found.Add(e.Key); break; }
            }
            return found;
        }
    }
}
