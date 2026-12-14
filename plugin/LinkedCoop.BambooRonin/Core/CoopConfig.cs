using System;
using System.Globalization;

namespace LinkedCoop.Core
{
    /// <summary>What this copy of the game was told on its command line.</summary>
    public class CoopConfig
    {
        /// <summary>0 = not a co-op launch (the mod does nothing), 1 = host, 2 = guest.</summary>
        public int Player;
        public int Port = 47810;
        /// <summary>"kbm" or "pad": the only kind of device this copy listens to.</summary>
        public string Input = "kbm";
        /// <summary>Which controller this copy reads, 1 to 4; 0 = the first one that is connected.</summary>
        public int Pad;
        /// <summary>1-based monitor to fill, 0 = leave the window alone.</summary>
        public int Monitor;
        /// <summary>Music volume 0..1, negative = leave the game's setting.</summary>
        public float Music = -1f;
        /// <summary>Most frames a second this copy draws; 0 = leave the game's own setting.</summary>
        public int Fps;
        /// <summary>"medium" or "low" turns this copy's graphics down; empty = leave the game's own settings.</summary>
        public string Graphics = string.Empty;
        /// <summary>Test aid: this copy walks and swings by itself.</summary>
        public bool Bot;
        /// <summary>Test aid: the host starts a new run from the menu by itself once the guest is connected.</summary>
        public bool AutoStart;

        public bool Enabled => Player == 1 || Player == 2;
        public bool IsHost => Player == 1;

        public static CoopConfig FromArgs(string[] args)
        {
            var config = new CoopConfig();
            for (int i = 0; i < args.Length; i++)
            {
                string next = i + 1 < args.Length ? args[i + 1] : null;
                switch (args[i].ToLowerInvariant())
                {
                    case "--coop-player": int.TryParse(next, out config.Player); break;
                    case "--coop-port": int.TryParse(next, out config.Port); break;
                    case "--coop-input": if (next != null) config.Input = next.ToLowerInvariant(); break;
                    case "--coop-pad": int.TryParse(next, out config.Pad); break;
                    case "--coop-monitor": int.TryParse(next, out config.Monitor); break;
                    case "--coop-music": float.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out config.Music); break;
                    case "--coop-fps": int.TryParse(next, out config.Fps); break;
                    case "--coop-graphics": if (next != null) config.Graphics = next.ToLowerInvariant(); break;
                    case "--coop-bot": config.Bot = true; break;
                    case "--coop-autostart": config.AutoStart = true; break;
                }
            }
            return config;
        }
    }
}
