using System;
using System.Collections.Generic;
using System.IO;
using NuclearOption.SceneLoading;

namespace NOBlackBox
{
    public static class Helpers
    {
        public static (bool isFolder, bool success) IsFileOrFolder(string path)
        {
            try
            {
                var attr = File.GetAttributes(path);
                return attr.HasFlag(FileAttributes.Directory) ? (true, true)! : (false, true)!;
            }
            catch (FileNotFoundException)
            {
                return (false, false);
            }
        }

        // Tomo's Nukes 2026-12-17 (game 0.35, build 27462488): the loaded map, for MapId and the file name. MapSettingsManager
        // and MapLoader.CurrentMap are gone. The game's new keys are names ("Heartland", "Ignus Archipelago", "Inland"); the
        // recordings, the viewer and the replay poster key on the map object's name, as before: Terrain1, Terrain_naval and the
        // new Terrain_inland1. The game's own Tacview header reads the same name (ACMITelemetryManager.InternalStartRecording).
        internal static string CurrentMapName()
        {
            try
            {
                LevelInfo level = NetworkSceneSingleton<LevelInfo>.i;
                if (level != null && level.LoadedMapSettings != null)
                {
                    string name = level.LoadedMapSettings.name.Replace("(Clone)", "").Trim();
                    if (name != "") return name;
                }
            }
            catch (Exception) { }
            try
            {
                MapDetails details = MapLoader.i.CurrentDetails;
                if (details != null)
                {
                    string[] old = details.AlternativeJsonKey;   // the key before 0.35, the map object's name
                    if (old != null && old.Length > 0 && !string.IsNullOrEmpty(old[0])) return old[0];
                    if (!string.IsNullOrEmpty(details.JsonKey.Path)) return details.JsonKey.Path;
                }
            }
            catch (Exception) { }
            return "Unknown";
        }

        public static (float, float) CartesianToGeodetic(float U /* X */, float V /* Z */)
        {
            //Stupid simplification but it works.
            float longArc = (float)Math.PI * 6378137;
            float latArc = longArc / 2;

            float latitude = V * 90 / latArc;
            float longitude = U * 180 / longArc;

            return (latitude, longitude);
        }
    }
}
