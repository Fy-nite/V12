using System.Reflection;

namespace V12.Bindings
{
    /// <summary>
    /// Locates the host's assembly slot: every <c>V12*.dll</c> a renderer host
    /// (NovaV2, headless, ...) ships beside the executable, including modules
    /// nothing references compile-time (<c>V12.Voxel</c>, <c>V12.Skeletal</c>,
    /// <c>V12.Vehicle</c>, ...).
    ///
    /// Those modules are present on disk but not loaded, and component types
    /// resolve only among loaded assemblies - so a game world (or a project
    /// script) using e.g. <c>VoxelPlanetComponent</c> silently lost the type
    /// unless something happened to load the assembly first. The pak loader
    /// force-loads the slot before a pak's worlds parse, and the script
    /// compiler references the slot's assemblies as metadata, so both paths
    /// see the full module set.
    ///
    /// Directory probing, most authoritative first: the folders the
    /// already-loaded V12 assemblies actually live in (the running host's
    /// slot, flat or nested), then the AppDomain base directory and the
    /// executable's folder, each plus any <c>data_*</c> child (the Godot host
    /// layout: <c>bin/data_NovaV2.Host_&lt;rid&gt;/</c>). On hosts with no real
    /// filesystem slot (single-file, in-memory) this simply finds nothing.
    /// </summary>
    public static class HostAssemblyProbe
    {
        /// <summary>Host-slot candidate directories, most authoritative first, de-duplicated.</summary>
        public static IReadOnlyList<string> CandidateDirectories()
        {
            var dirs = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Add(string? dir)
            {
                if (string.IsNullOrWhiteSpace(dir)) return;
                string full;
                try { full = Path.GetFullPath(dir); } catch { return; }
                if (seen.Add(full)) dirs.Add(full);
            }

            // Where the running host's V12 assemblies actually live. This is the
            // ground truth under both flat layouts and the nested Godot layout.
            try
            {
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    string? name = null;
                    string? location = null;
                    try { name = assembly.GetName().Name; location = assembly.Location; } catch { }
                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(location)) continue;
                    if (!name.StartsWith("V12", StringComparison.OrdinalIgnoreCase)) continue;
                    Add(Path.GetDirectoryName(location));
                }
            }
            catch { }

            var seeds = new List<string>();
            try { seeds.Add(AppDomain.CurrentDomain.BaseDirectory); } catch { }
            try { seeds.Add(AppContext.BaseDirectory); } catch { }
            try
            {
                string? processPath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(processPath)) seeds.Add(Path.GetDirectoryName(processPath)!);
            }
            catch { }

            foreach (string seed in seeds)
            {
                Add(seed);
                try
                {
                    foreach (string child in Directory.GetDirectories(seed))
                    {
                        if (Path.GetFileName(child).StartsWith("data_", StringComparison.OrdinalIgnoreCase))
                            Add(child);
                    }
                }
                catch { }
            }

            return dirs.Where(d =>
            {
                try { return Directory.Exists(d); } catch { return false; }
            }).ToList();
        }

        /// <summary>
        /// Every managed <c>V12*.dll</c> in the host slot, de-duplicated by
        /// simple name (first directory wins). Native/corrupt files that merely
        /// match the name are skipped.
        /// </summary>
        public static IReadOnlyList<string> ManagedV12Dlls()
        {
            var bySimpleName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (string dir in CandidateDirectories())
            {
                string[] files;
                try { files = Directory.GetFiles(dir, "V12*.dll"); }
                catch { continue; }

                foreach (string file in files)
                {
                    string simpleName = Path.GetFileNameWithoutExtension(file);
                    if (bySimpleName.ContainsKey(simpleName)) continue;

                    try { _ = AssemblyName.GetAssemblyName(file); }
                    catch { continue; }

                    bySimpleName[simpleName] = file;
                }
            }

            return bySimpleName.Values.ToList();
        }
    }
}
