using System.IO;
using LinkedCoop.Core;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Both copies play into the same speakers, so there is one set of volume sliders: player 1's. Player 2's copy
    /// follows them (with its music off when the app asked for that, since both copies play the same track).
    /// Everything else in the options stays each player's own.
    /// </summary>
    public static class SoundSync
    {
        private static float sentMusic = -1f;
        private static float sentEffects = -1f;
        private static float nextSendAt;
        private static float nextApplyAt;
        private static float hostMusic = -1f;
        private static float hostEffects = -1f;
        private static bool wasLogged;

        /// <summary>Player 1: pass the volumes on when they change, and every few seconds in case player 2 only just got there.</summary>
        public static void UpdateHost(bool isConnected, System.Action<byte, System.Action<BinaryWriter>> send)
        {
            AudioManager audio = AudioManager.instance;
            if (!isConnected || !audio)
            {
                sentMusic = -1f;
                return;
            }
            float music = audio.MusicMasterVolume;
            float effects = audio.SFXMasterVolume;
            float now = Time.unscaledTime;
            bool isChanged = !Mathf.Approximately(music, sentMusic) || !Mathf.Approximately(effects, sentEffects);
            if (!isChanged && now < nextSendAt)
            {
                return;
            }
            sentMusic = music;
            sentEffects = effects;
            nextSendAt = now + 5f;
            send(Session.MsgSound, w =>
            {
                w.Write(music);
                w.Write(effects);
            });
        }

        public static void Receive(BinaryReader reader)
        {
            hostMusic = reader.ReadSingle();
            hostEffects = reader.ReadSingle();
            nextApplyAt = 0f;
        }

        /// <summary>Player 2: keep this copy at player 1's volumes, also after this copy's own sliders were moved.</summary>
        public static void UpdateGuest(CoopConfig config)
        {
            AudioManager audio = AudioManager.instance;
            float now = Time.unscaledTime;
            if (!audio || now < nextApplyAt)
            {
                return;
            }
            nextApplyAt = now + 0.5f;
            // Until player 1's volumes are known only the music choice from the app can be carried out.
            float music = config.Music >= 0f ? config.Music : hostMusic;
            if (music >= 0f && !Mathf.Approximately(audio.MusicMasterVolume, music))
            {
                audio.SetMusicVolume(music);
            }
            if (hostEffects >= 0f && !Mathf.Approximately(audio.SFXMasterVolume, hostEffects))
            {
                audio.SetSFXVolume(hostEffects);
            }
            if (!wasLogged && hostEffects >= 0f)
            {
                wasLogged = true;
                Plugin.Log($"Sound follows player 1's sliders (music {music:0.00}, effects {hostEffects:0.00}).");
            }
        }
    }
}
