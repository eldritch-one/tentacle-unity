// Copyright Tentacle. All Rights Reserved.
using System.Collections.Generic;
using System.IO;
using Tcl.Json;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Tcl
{
    /// <summary>
    /// Puts Tentacle's core in a WebGL build that runs it: the core built for web
    /// pages, with its license files, in the build's
    /// <c>StreamingAssets/TentacleCore</c> folder, where the package's
    /// <c>TentacleCore.jslib</c> loads it from.
    ///
    /// The same rule as the native library's (<see cref="CoreInBuilds"/>): a
    /// build carries it when its <see cref="TentacleSettings.BuildMode"/> is
    /// Embedded, or when <see cref="TentacleSettings.IncludeCoreInPairedBuilds"/>
    /// asks for it, and otherwise carries none of it, the license files included.
    ///
    /// A page cannot list a folder on its server, so the config files Embedded
    /// mode applies as it starts go beside the core too, as one file of their
    /// texts (<c>config-files.json</c>), read from the settings' config folder
    /// as the build is made.
    /// </summary>
    // The core is in the package's Runtime/Plugins/TentacleCore~ folder, which
    // Unity does not import (a folder whose name ends in ~), so the editor never
    // takes in its 6 MB of WebAssembly and a tarball install needs no .meta file
    // for it. `just unity::browser-core` installs it there, and the package ships it.
    internal sealed class CoreInWebBuilds : IPostprocessBuildWithReport
    {
        /// <summary>The folder in the package holding the core built for web pages.</summary>
        internal const string PackageFolderName = "TentacleCore~";

        /// <summary>The file in the core's folder the config files' texts go in.</summary>
        internal const string ConfigFilesName = "config-files.json";

        /// <summary>The files the core's folder must hold to run: the module, and the WebAssembly beside it.</summary>
        internal static readonly string[] CoreFileNames = { "tentacle_wasm.js", "tentacle_wasm_bg.wasm" };

        /// <inheritdoc />
        public int callbackOrder => 0;

        /// <inheritdoc />
        public void OnPostprocessBuild(BuildReport report)
        {
            if (report.summary.platform != BuildTarget.WebGL || !CoreInBuilds.ShipsCore()) return;
            var settings = CoreInBuilds.SettingsSource();
            Ship(PackageCoreFolder(), report.summary.outputPath, Tentacle.ConfigFolderPath(settings));
        }

        /// <summary>The package's folder holding the core built for web pages, or null when the package cannot be found.</summary>
        internal static string PackageCoreFolder()
        {
            var package = PackageInfo.FindForAssembly(typeof(CoreInWebBuilds).Assembly);
            if (package == null) return null;
            return Path.Combine(package.resolvedPath, "Runtime", "Plugins", PackageFolderName);
        }

        /// <summary>
        /// Copies the core in <paramref name="sourceFolder"/>, all of it, into the
        /// WebGL build at <paramref name="buildFolder"/> as
        /// <c>StreamingAssets/TentacleCore</c>, with the texts of the config files
        /// in <paramref name="configFolder"/>, and returns the files it wrote.
        /// Reports an error, and writes nothing, when the package holds no core.
        /// </summary>
        internal static List<string> Ship(string sourceFolder, string buildFolder, string configFolder)
        {
            var written = new List<string>();
            var missing = new List<string>();
            foreach (var name in CoreFileNames)
            {
                if (sourceFolder == null || !File.Exists(Path.Combine(sourceFolder, name))) missing.Add(name);
            }
            if (missing.Count > 0)
            {
                Debug.LogError(
                    "[Tentacle] This WebGL build runs Tentacle in Embedded mode, but the Tentacle package holds no core for web pages ("
                    + string.Join(", ", missing.ToArray()) + " missing from " + (sourceFolder ?? "the package")
                    + "), so Embedded mode can't start in it. Reinstall the Tentacle package.");
                return written;
            }

            var target = Path.Combine(buildFolder, "StreamingAssets", TentacleBrowserCore.FolderName);
            if (Directory.Exists(target)) Directory.Delete(target, true);
            Copy(sourceFolder, target, written);
            foreach (var name in CoreLicenseBuildStep.LicenseFileNames)
            {
                if (!File.Exists(Path.Combine(target, name)))
                {
                    Debug.LogWarning(
                        "[Tentacle] " + name + " is missing from " + sourceFolder
                        + ", so the build carries Tentacle's core without it. Reinstall the Tentacle package.");
                }
            }

            var texts = new List<JsonValue>();
            foreach (var text in TentacleConfigFiles.Read(configFolder)) texts.Add(JsonValue.FromString(text));
            var configFiles = Path.Combine(target, ConfigFilesName);
            File.WriteAllText(configFiles, JsonValue.FromArray(texts).ToJson());
            written.Add(configFiles);
            return written;
        }

        /// <summary>Copies the folder <paramref name="source"/> to <paramref name="target"/>, noting each file in <paramref name="written"/>.</summary>
        private static void Copy(string source, string target, List<string> written)
        {
            Directory.CreateDirectory(target);
            foreach (var file in Directory.GetFiles(source))
            {
                var copy = Path.Combine(target, Path.GetFileName(file));
                File.Copy(file, copy, true);
                written.Add(copy);
            }
            foreach (var folder in Directory.GetDirectories(source))
            {
                Copy(folder, Path.Combine(target, Path.GetFileName(folder)), written);
            }
        }
    }
}
