using System;
using System.Runtime.InteropServices;
using System.Speech.Synthesis;

namespace Sona.Installer
{
    /// <summary>
    /// The program's own voice (Windows' SAPI, through System.Speech), so
    /// that each step is heard even with no screen reader running. With
    /// NVDA, Narrator or JAWS running it is off at first, so two voices don't
    /// talk at once; the "Speak each step" check box switches it either way.
    /// </summary>
    public sealed class Speaker : IDisposable
    {
        SpeechSynthesizer synth;
        public bool Enabled;

        public Speaker()
        {
            Enabled = !ScreenReaderRunning();
            try
            {
                synth = new SpeechSynthesizer();
                synth.SetOutputToDefaultAudioDevice();
                synth.Rate = 0;
            }
            catch (Exception)
            {
                synth = null;   // no voice installed, or no sound card
            }
        }

        public bool Available => synth != null;

        /// <summary>Says a sentence, cutting off whatever was being said, unless it is told to wait.</summary>
        public void Say(string text, bool interrupt = true)
        {
            if (!Enabled || synth == null || string.IsNullOrWhiteSpace(text)) return;
            try
            {
                if (interrupt) synth.SpeakAsyncCancelAll();
                synth.SpeakAsync(text);
            }
            catch (Exception) { }
        }

        public void Stop()
        {
            try { synth?.SpeakAsyncCancelAll(); } catch (Exception) { }
        }

        public void Dispose()
        {
            try { synth?.Dispose(); } catch (Exception) { }
            synth = null;
        }

        /// <summary>Whether Windows says a screen reader is running (NVDA, Narrator and JAWS all tell it).</summary>
        public static bool ScreenReaderRunning()
        {
            bool on = false;
            try { SystemParametersInfo(SpiGetScreenReader, 0, ref on, 0); } catch (Exception) { }
            return on;
        }

        const uint SpiGetScreenReader = 0x0046;

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SystemParametersInfo(uint action, uint param, ref bool value, uint winIni);
    }
}
