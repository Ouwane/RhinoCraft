using Rhino;

namespace RhinoCraft
{
    /// <summary>Persistent user settings (stored by Rhino in the plug-in settings xml).</summary>
    internal static class Settings
    {
        private static PersistentSettings S => RhinoCraftPlugin.Instance.Settings;

        public static double MouseSensitivity
        {
            get => S.GetDouble("MouseSensitivity", 0.12);
            set => S.SetDouble("MouseSensitivity", value);
        }

        public static double Fov
        {
            get => S.GetDouble("Fov", 70.0);
            set => S.SetDouble("Fov", value);
        }

        /// <summary>Length of a full day/night cycle in minutes (Minecraft = 20).</summary>
        public static double DayMinutes
        {
            get => S.GetDouble("DayMinutes", 20.0);
            set => S.SetDouble("DayMinutes", value);
        }

        public static double Volume
        {
            get => S.GetDouble("Volume", 0.8);
            set => S.SetDouble("Volume", value);
        }

        /// <summary>Multiplier specifically for footstep / jump / land sound volume (0..1.5).</summary>
        public static double FootstepVolume
        {
            get => S.GetDouble("FootstepVolume", 0.45);
            set => S.SetDouble("FootstepVolume", value);
        }

        public static bool Music
        {
            get => S.GetBool("Music", true);
            set => S.SetBool("Music", value);
        }

        /// <summary>Switch the game viewport to the lightweight 'SunLite SketchUp' display mode (auto-created if missing).</summary>
        public static bool UseSunLiteMode
        {
            get => S.GetBool("UseSunLiteMode", true);
            set => S.SetBool("UseSunLiteMode", value);
        }

        /// <summary>Enable our custom lightweight chunked GPU shadow & sky-light engine.</summary>
        public static bool EnableLiteShadows
        {
            get => S.GetBool("EnableLiteShadows", true);
            set => S.SetBool("EnableLiteShadows", value);
        }

        /// <summary>0 = Auto (enable Turbo on large files), 1 = Force Turbo Direct-GPU, 2 = Force Native Rhino</summary>
        public static int TurboModePref
        {
            get => S.GetInteger("TurboModePref", 0);
            set => S.SetInteger("TurboModePref", value);
        }

        /// <summary>Render & shadow distance in meters (Minecraft style, default 260m).</summary>
        public static double RenderDistance
        {
            get => S.GetDouble("RenderDistance", 260.0);
            set => S.SetDouble("RenderDistance", value);
        }

        /// <summary>Drive the document sun with the in-game day/night cycle (off by default to keep viewport fast).</summary>
        public static bool DriveDocSun
        {
            get => S.GetBool("DriveDocSun", false);
            set => S.SetBool("DriveDocSun", value);
        }

        /// <summary>Infinite grass ground plane under the model (Minecraft "superflat").</summary>
        public static bool VirtualGround
        {
            get => S.GetBool("VirtualGround", true);
            set => S.SetBool("VirtualGround", value);
        }

        public static bool ShowButtons
        {
            get => S.GetBool("ShowButtons", true);
            set => S.SetBool("ShowButtons", value);
        }

        /// <summary>0 = first person, 1 = third person (back), 2 = third person (front)</summary>
        public static int CameraMode
        {
            get => S.GetInteger("CameraMode", 0);
            set => S.SetInteger("CameraMode", value);
        }

        /// <summary>Character size multiplier relative to real-world 1.80 m (1.0 = real human height).</summary>
        public static double PlayerScale
        {
            get => S.GetDouble("PlayerScale", 1.0);
            set => S.SetDouble("PlayerScale", value);
        }
    }
}
