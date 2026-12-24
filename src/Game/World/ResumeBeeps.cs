using BepInEx.Configuration;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    internal static class ResumeBeeps
    {
        private static ConfigEntry<float> _volume;
        private static AudioSource _source;
        private static AudioClip _tick, _go;

        internal static void Bind()
        {
            _volume = ConfigKeys.Bind(ConfigKeys.Ui, "ResumeCountdownVolume", 0.5f, new ConfigDescription(
                "Volume of the beeps counting down to the end of a multiplayer pause (0 = silent). Never plays with -ct-quiet.",
                new AcceptableValueRange<float>(0f, 1f)));
        }

        private static float Volume => Mathf.Clamp01(_volume?.Value ?? 0.5f);

        internal static void Tick() => Play(ref _tick, "ct_resume_tick", 880f, 880f, 0.13f);

        internal static void Go() => Play(ref _go, "ct_resume_go", 1318.5f, 1760f, 0.28f);

        private static void Play(ref AudioClip clip, string name, float from, float to, float seconds)
        {
            float vol = Volume;
            if (vol <= 0f || CtConfig.Quiet) return;
            try
            {
                if (clip == null) clip = Make(name, from, to, seconds);
                if (_source == null)
                {
                    var go = new GameObject("CT_ResumeBeeps");
                    Object.DontDestroyOnLoad(go);
                    go.hideFlags = HideFlags.HideAndDontSave;
                    _source = go.AddComponent<AudioSource>();
                    _source.playOnAwake = false;
                    _source.spatialBlend = 0f;
                    _source.ignoreListenerPause = true;
                }
                _source.PlayOneShot(clip, vol);
            }
            catch (System.Exception e) { CtLog.Debug("[World] pause: countdown beep: " + e.Message); }
        }

        private static AudioClip Make(string name, float from, float to, float seconds)
        {
            const int rate = 44100;
            int n = (int)(rate * seconds);
            var data = new float[n];
            float phase = 0f;
            for (int i = 0; i < n; i++)
            {
                float k = i / (float)n;
                phase += 2f * Mathf.PI * Mathf.Lerp(from, to, k < 0.5f ? 0f : 1f) / rate;
                float env = Mathf.Min(1f, i / (rate * 0.004f)) * Mathf.Pow(1f - k, 1.5f);
                data[i] = Mathf.Sin(phase) * env * 0.5f;
            }
            var clip = AudioClip.Create(name, n, 1, rate, false);
            clip.SetData(data, 0);
            clip.hideFlags = HideFlags.DontSave;
            return clip;
        }
    }
}
