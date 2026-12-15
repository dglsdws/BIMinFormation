using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace BIMinFormation.Revit
{
    /// <summary>
    /// User preferences in <c>%AppData%\BIMinFormation\settings.txt</c> (key=value, UTF-8). The project profile is kept
    /// in the .rvt.
    /// </summary>
    internal sealed class PluginSettings
    {
        public static string FilePath { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BIMinFormation", "settings.txt");

        public string? IdsFolder { get; set; }

        /// <summary>
        /// The .ids file chosen as the source (its name, in <see cref="IdsFolder"/>); <c>null</c> = the whole folder. A new model
        /// takes the source chosen, not the whole folder (report of 10/12/2026).
        /// </summary>
        public string? IdsFile { get; set; }

        /// <summary>Interface language: <c>auto</c> (Revit's), <c>pt-BR</c> or <c>en</c>.</summary>
        public string Language { get; set; } = Auto;

        /// <summary>The field windows show the fields the exporter of this Revit does not write (default: hidden).</summary>
        public bool ShowNotExported { get; set; }

        /// <summary>The last tab of the Data window (<c>Project</c>, <c>Spatial</c>, <c>Elements</c>); <c>null</c> = the first.</summary>
        public string? DataTab { get; set; }

        /// <summary>Size of the Data window when it was closed (pixels); 0 = the default.</summary>
        public int DataWidth { get; set; }

        public int DataHeight { get; set; }

        /// <summary>
        /// Width of the list on the left of the Spatial Elements and Elements tabs (pixels, plan I.16 V1); the two tabs share
        /// it; 0 = the default.
        /// </summary>
        public int DataListWidth { get; set; }

        /// <summary>Filter of the field panels (plan, I.15 U3): <c>required</c>, <c>pending</c> or <c>all</c>; the three tabs share it.</summary>
        public string FieldFilter { get; set; } = "required";

        /// <summary>Theme of the windows (plan, I.15 U6): <c>auto</c> (follow Revit), <c>light</c> or <c>dark</c>.</summary>
        public string Theme { get; set; } = Auto;

        /// <summary>Folder of the last IFC exported by the Export window (plan, I.27).</summary>
        public string? ExportFolder { get; set; }

        /// <summary>Base configuration last chosen in the Export window (plan, I.27).</summary>
        public string? ExportBase { get; set; }

        public const string Auto = "auto";

        public static PluginSettings Load()
        {
            var settings = new PluginSettings();
            try
            {
                if (!File.Exists(FilePath))
                {
                    return settings;
                }

                foreach (string line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    int separator = line.IndexOf('=');
                    if (separator <= 0)
                    {
                        continue;
                    }

                    string key = line.Substring(0, separator).Trim();
                    string value = line.Substring(separator + 1).Trim();
                    if (key == "idsFolder" && value.Length > 0)
                    {
                        settings.IdsFolder = value;
                    }
                    else if (key == "idsFile" && value.Length > 0)
                    {
                        settings.IdsFile = value;
                    }
                    else if (key == "showNotExported")
                    {
                        settings.ShowNotExported = value == "true";
                    }
                    else if (key == "dataTab" && value.Length > 0)
                    {
                        settings.DataTab = value;
                    }
                    else if (key == "dataSize")
                    {
                        string[] parts = value.Split('x');
                        if (parts.Length == 2 && int.TryParse(parts[0], out int width) && int.TryParse(parts[1], out int height))
                        {
                            settings.DataWidth = width;
                            settings.DataHeight = height;
                        }
                    }
                    else if (key == "dataListWidth" && int.TryParse(value, out int listWidth) && listWidth > 0)
                    {
                        settings.DataListWidth = listWidth;
                    }
                    else if (key == "fieldFilter" && (value == "required" || value == "pending" || value == "all"))
                    {
                        settings.FieldFilter = value;
                    }
                    else if (key == "exportFolder" && value.Length > 0)
                    {
                        settings.ExportFolder = value;
                    }
                    else if (key == "exportBase" && value.Length > 0)
                    {
                        settings.ExportBase = value;
                    }
                    else if (key == "theme" && (value == Auto || value == "light" || value == "dark"))
                    {
                        settings.Theme = value;
                    }
                    else if (key == "language" && (value == Auto || value == Ids.Tr.Portuguese || value == Ids.Tr.English))
                    {
                        settings.Language = value;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("Could not read " + FilePath, ex);
            }

            return settings;
        }

        public void Save()
        {
            var lines = new List<string> { "idsFolder=" + (IdsFolder ?? ""), "idsFile=" + (IdsFile ?? ""), "language=" + Language, "showNotExported=" + (ShowNotExported ? "true" : "false"),
                "dataTab=" + (DataTab ?? ""), "dataSize=" + (DataWidth > 0 && DataHeight > 0 ? DataWidth + "x" + DataHeight : ""),
                "dataListWidth=" + (DataListWidth > 0 ? DataListWidth.ToString() : ""),
                "fieldFilter=" + FieldFilter, "theme=" + Theme, "exportFolder=" + (ExportFolder ?? ""), "exportBase=" + (ExportBase ?? "") };
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllLines(FilePath, lines, new UTF8Encoding(false));
        }
    }
}
