using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace AvaTrack.Editor
{
    /// <summary>
    /// Single source of truth for where verification suites write their reports, so runs are
    /// reproducible from the command line and never depend on an ad-hoc machine path.
    /// </summary>
    public static class VerificationReportPaths
    {
        /// <summary>Project root (the folder that contains Assets/ and Logs/).</summary>
        public static string ProjectRoot =>
            Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

        /// <summary>artifacts/verification under the project root.</summary>
        public static string ReportDirectory =>
            Path.Combine(ProjectRoot, "artifacts", "verification");

        /// <summary>StreamingAssets folder used by the verification fixtures.</summary>
        public static string StreamingAssets => Application.streamingAssetsPath;

        /// <summary>Resolves a report file path inside <see cref="ReportDirectory"/>, creating the folder.</summary>
        public static string Report(string fileName)
        {
            Directory.CreateDirectory(ReportDirectory);
            return Path.Combine(ReportDirectory, fileName);
        }

        /// <summary>Resolves a fixture under Assets/StreamingAssets.</summary>
        public static string Fixture(params string[] relativeParts)
        {
            string path = StreamingAssets;
            foreach (string part in relativeParts)
            {
                path = Path.Combine(path, part);
            }
            return path;
        }
    }
}
