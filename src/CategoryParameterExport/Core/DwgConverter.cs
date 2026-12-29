using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AvaTools.CategoryParameterExport.Core
{
    public enum DwgConverterKind { AutoCad, Oda }

    /// <summary>A program on this PC that turns a DXF into a DWG.</summary>
    public sealed class DwgConverterInfo
    {
        public DwgConverterKind Kind;
        public string Exe = "";
        public string Label = "";
    }

    public sealed class DwgConvertResult
    {
        public bool Ok;
        public string Message = "";
        public string Output = "";            // console output of the converter (for the log)
        public TimeSpan Elapsed;
    }

    /// <summary>
    /// DXF -> DWG through a converter installed on the PC. Writing DWG directly needs a licensed library (Autodesk
    /// RealDWG / ODA Teigha), so the plugin writes the DXF itself and lets one of these save it as DWG:
    ///   - AutoCAD (any AutoCAD-based product, not LT): its command-line engine accoreconsole.exe opens the DXF and runs
    ///     SAVEAS with a script - no window, no licence prompt;
    ///   - ODA File Converter (free download from the Open Design Alliance): ODAFileConverter.exe with folder arguments.
    /// The DXF is always kept; a failed conversion never removes it.
    /// </summary>
    public static class DwgConverter
    {
        /// <summary>DWG versions offered: label, AutoCAD SAVEAS keyword, ODA version keyword.</summary>
        public static readonly string[][] Versions =
        {
            new[] { "AutoCAD 2018 (2018 and later)", "2018", "ACAD2018" },
            new[] { "AutoCAD 2013", "2013", "ACAD2013" },
            new[] { "AutoCAD 2010", "2010", "ACAD2010" },
            new[] { "AutoCAD 2007", "2007", "ACAD2007" },
            new[] { "AutoCAD 2004", "2004", "ACAD2004" },
        };

        /// <summary>
        /// Converters found, best first: AutoCAD (newest version first), then ODA File Converter. <paramref name="extra"/> are
        /// further candidates (an accoreconsole.exe or ODAFileConverter.exe path, or a folder holding one).
        /// </summary>
        public static List<DwgConverterInfo> Find(IEnumerable<string> extra)
        {
            var found = new List<DwgConverterInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string> consider = path =>
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(path)) return;
                    path = path.Trim().Trim('"');
                    if (Directory.Exists(path))
                    {
                        foreach (var name in new[] { "accoreconsole.exe", "ODAFileConverter.exe" })
                            if (File.Exists(Path.Combine(path, name))) { path = Path.Combine(path, name); break; }
                    }
                    if (!File.Exists(path) || !seen.Add(Path.GetFullPath(path))) return;
                    string file = Path.GetFileName(path);
                    string folder = Path.GetFileName(Path.GetDirectoryName(path) ?? "") ?? "";
                    if (file.Equals("accoreconsole.exe", StringComparison.OrdinalIgnoreCase))
                        found.Add(new DwgConverterInfo { Kind = DwgConverterKind.AutoCad, Exe = path, Label = folder + " (accoreconsole)" });
                    else if (file.Equals("ODAFileConverter.exe", StringComparison.OrdinalIgnoreCase))
                        found.Add(new DwgConverterInfo { Kind = DwgConverterKind.Oda, Exe = path, Label = "ODA File Converter (" + folder + ")" });
                }
                catch { }
            };
            if (extra != null) foreach (var p in extra) consider(p);
            foreach (var root in ProgramFolders())
            {
                // AutoCAD and its verticals (Civil 3D, Plant 3D, MEP...) install under "Autodesk\AutoCAD <year>"
                foreach (var dir in Dirs(Path.Combine(root, "Autodesk")).Where(d => Path.GetFileName(d).StartsWith("AutoCAD", StringComparison.OrdinalIgnoreCase))
                                                                          .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
                    consider(dir);
                foreach (var dir in Dirs(Path.Combine(root, "ODA")).OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
                    consider(dir);
            }
            return found.OrderBy(c => c.Kind == DwgConverterKind.AutoCad ? 0 : 1).ToList();
        }

        private static IEnumerable<string> ProgramFolders()
        {
            var list = new List<string>();
            foreach (var v in new[] { "ProgramW6432", "ProgramFiles", "ProgramFiles(x86)" })
            {
                string p = Environment.GetEnvironmentVariable(v);
                if (!string.IsNullOrEmpty(p) && !list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p);
            }
            return list;
        }

        private static IEnumerable<string> Dirs(string path)
        {
            try { return Directory.Exists(path) ? Directory.GetDirectories(path) : new string[0]; } catch { return new string[0]; }
        }

        /// <summary>
        /// Converts <paramref name="dxf"/> to <paramref name="dwg"/> (which must not exist yet). <paramref name="version"/> is a
        /// row of <see cref="Versions"/>. Waits for the converter, polling <paramref name="canceled"/> (the converter is
        /// stopped then) up to <paramref name="timeout"/>.
        /// </summary>
        public static DwgConvertResult Convert(DwgConverterInfo c, string dxf, string dwg, string[] version, Func<bool> canceled, TimeSpan timeout)
        {
            var watch = Stopwatch.StartNew();
            var result = new DwgConvertResult();
            dxf = Path.GetFullPath(dxf);                  // the converter runs in the work folder: relative paths would point there
            dwg = Path.GetFullPath(dwg);
            string work = WorkFolder();
            try
            {
                Directory.CreateDirectory(work);
                string produced;
                ProcessStartInfo psi;
                if (c.Kind == DwgConverterKind.AutoCad)
                {
                    // The script names files in the system code page: paths it cannot spell go through the (ASCII) work folder.
                    Encoding ansi = AnsiEncoding();
                    string input = dxf;
                    if (!Spellable(input, ansi)) { input = Path.Combine(work, "in.dxf"); File.Copy(dxf, input); }
                    produced = Spellable(dwg, ansi) ? dwg : Path.Combine(work, "out.dwg");
                    string script = Path.Combine(work, "convert.scr");
                    File.WriteAllText(script, "FILEDIA 0\r\n_.SAVEAS " + version[1] + " \"" + produced + "\"\r\n", ansi);
                    psi = new ProcessStartInfo(c.Exe, "/i \"" + input + "\" /s \"" + script + "\" /l en-US");
                }
                else
                {
                    // ODAFileConverter "in folder" "out folder" version type recurse audit "filter": the filter is the DXF's file name.
                    string inFolder = Path.GetDirectoryName(Path.GetFullPath(dxf)) ?? ".";
                    string outFolder = Path.Combine(work, "out");
                    Directory.CreateDirectory(outFolder);
                    produced = Path.Combine(outFolder, Path.GetFileNameWithoutExtension(dxf) + ".dwg");
                    psi = new ProcessStartInfo(c.Exe, "\"" + inFolder + "\" \"" + outFolder + "\" " + version[2] + " DWG 0 1 \"" + Path.GetFileName(dxf) + "\"");
                }
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.WorkingDirectory = work;
                var output = new StringBuilder();
                using (var p = new Process { StartInfo = psi })
                {
                    DataReceivedEventHandler collect = (s, e) => { if (e.Data != null) lock (output) { if (output.Length < 200000) output.AppendLine(e.Data.Replace("\0", "")); } };
                    p.OutputDataReceived += collect;
                    p.ErrorDataReceived += collect;
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    while (!p.WaitForExit(250))
                    {
                        bool stop = canceled != null && canceled();
                        if (stop || watch.Elapsed > timeout)
                        {
                            try { p.Kill(); } catch { }
                            p.WaitForExit(5000);
                            lock (output) result.Output = output.ToString();
                            if (stop) throw new ExportCanceledException();
                            result.Message = "the converter did not finish within " + timeout.TotalMinutes.ToString("0", CultureInfo.InvariantCulture) + " minutes and was stopped";
                            return result;
                        }
                    }
                    p.WaitForExit();
                    lock (output) result.Output = output.ToString();
                    if (!File.Exists(produced) || new FileInfo(produced).Length == 0)
                    {
                        result.Message = "the converter ended (exit code " + p.ExitCode.ToString(CultureInfo.InvariantCulture) + ") without writing the DWG";
                        return result;
                    }
                }
                if (!string.Equals(produced, dwg, StringComparison.OrdinalIgnoreCase)) File.Move(produced, dwg);
                result.Ok = true;
                result.Message = "converted by " + c.Label;
                return result;
            }
            catch (ExportCanceledException) { throw; }
            catch (Exception ex)
            {
                result.Message = ex.GetType().Name + ": " + ex.Message;
                return result;
            }
            finally
            {
                result.Elapsed = watch.Elapsed;
                try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
            }
        }

        /// <summary>A new, empty work folder with an ASCII path when possible (ProgramData, else the user's temp folder).</summary>
        private static string WorkFolder()
        {
            string name = Path.Combine("AVA Tools", "dwg-" + Guid.NewGuid().ToString("N").Substring(0, 12));
            string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (!string.IsNullOrEmpty(common) && common.All(ch => ch < 128))
            {
                try
                {
                    string p = Path.Combine(common, name);
                    Directory.CreateDirectory(p);
                    return p;
                }
                catch { }
            }
            return Path.Combine(Path.GetTempPath(), name);
        }

        private static Encoding AnsiEncoding()
        {
            try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage); } catch { return Encoding.ASCII; }
        }

        /// <summary>True when the text survives a round trip through the encoding (no character replaced).</summary>
        public static bool Spellable(string text, Encoding enc)
        {
            try { return enc.GetString(enc.GetBytes(text)) == text; } catch { return false; }
        }
    }
}
