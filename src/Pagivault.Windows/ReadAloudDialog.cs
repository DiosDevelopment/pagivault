using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Speech.Synthesis;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Pagivault.Windows
{
    internal sealed class ReadAloudDialog : Form
    {
        private readonly SandboxDocument document;
        private readonly int page;
        private readonly Stream waveOutput;
        private readonly ComboBox scope, voices;
        private readonly Button play, pause, stop;
        private readonly TextBox text;
        private readonly Label status;
        private CancellationTokenSource pending;
        private SpeechSynthesizer speech;
        private SpeechPreviewData preview;
        private Prompt active;
        private bool paused, stopping;
        private string unavailable;

        internal Task PreviewReady { get; private set; }

        internal ReadAloudDialog(SandboxDocument document, int page, Stream waveOutput = null)
        {
            this.document = document;
            this.page = page;
            this.waveOutput = waveOutput;
            PreviewReady = Task.FromResult(0);
            Text = "Read tagged text aloud";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(685, 470);
            MinimumSize = new Size(540, 325);
            ShowInTaskbar = false;
            var options = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, Padding = new Padding(8, 6, 8, 0) };
            scope = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 165, AccessibleName = "Reading scope" };
            scope.Items.AddRange(new object[] { "Current page (" + (page + 1) + ")", "Whole document" });
            scope.SelectedIndex = 0;
            voices = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 245, AccessibleName = "Windows speech voice" };
            voices.DisplayMember = "Name";
            options.Controls.AddRange(new Control[] { scope, voices });
            text = new TextBox { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
                AccessibleName = "Text to be spoken in logical reading order" };
            status = new Label { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(8, 5, 8, 0),
                AccessibleName = "Read aloud status" };
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(8, 6, 8, 0) };
            play = new Button { Text = "&Play", AutoSize = true };
            pause = new Button { Text = "Pa&use", AutoSize = true };
            stop = new Button { Text = "&Stop", AutoSize = true };
            var close = new Button { Text = "&Close", AutoSize = true, DialogResult = DialogResult.Cancel };
            actions.Controls.AddRange(new Control[] { play, pause, stop, close });
            Controls.Add(text);
            Controls.Add(status);
            Controls.Add(actions);
            Controls.Add(options);
            CancelButton = close;
            ActiveControl = scope;
            Shown += delegate { OpenVoiceSelector(); PreviewReady = LoadPreview(); };
            scope.SelectedIndexChanged += delegate { PreviewReady = LoadPreview(); };
            voices.SelectedIndexChanged += delegate { RefreshButtons(); };
            play.Click += delegate { Play(); };
            pause.Click += delegate { PauseOrResume(); };
            stop.Click += delegate { Stop(); };
            RefreshButtons();
        }

        private void OpenVoiceSelector()
        {
            try
            {
                speech = new SpeechSynthesizer();
                var installed = speech.GetInstalledVoices().Where(item => item.Enabled &&
                    item.VoiceInfo.Id.StartsWith("TTS_MS_", StringComparison.OrdinalIgnoreCase) &&
                    item.VoiceInfo.Name.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase))
                    .Select(item => item.VoiceInfo).OrderBy(item => item.Name, StringComparer.CurrentCulture).ToArray();
                voices.Items.AddRange(installed);
                if (installed.Length == 0) unavailable = "A Windows desktop speech voice is unavailable.";
                if (waveOutput != null && installed.Length != 0) speech.SetOutputToWaveStream(waveOutput);
                speech.SpeakCompleted += Finished;
            }
            catch (Exception error)
            {
                voices.Items.Clear();
                unavailable = "Windows speech is unavailable. " + error.Message;
            }
        }

        private async Task LoadPreview()
        {
            if (pending != null) pending.Cancel();
            var request = new CancellationTokenSource();
            pending = request;
            preview = null;
            text.Clear();
            status.Text = "Preparing tagged text…";
            RefreshButtons();
            try
            {
                var result = await document.ReadSpeechPreview(scope.SelectedIndex == 0 ? page : -1, request.Token);
                if (IsDisposed || request.IsCancellationRequested || pending != request) return;
                if (result == null || result.Text == null || result.Text.Length > SpeechPreviewData.CharacterLimit)
                    throw new InvalidDataException("The worker returned an invalid speech preview.");
                preview = result;
                text.Text = result.Text;
                text.Select(0, 0);
                if (voices.SelectedIndex < 0 && voices.Items.Count != 0)
                    voices.SelectedIndex = ChooseVoice(voices.Items.Cast<VoiceInfo>().ToArray(), result.Language);
                status.Text = ReadyStatus();
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!IsDisposed && pending == request) status.Text = error.Message;
            }
            finally
            {
                if (pending == request)
                {
                    pending = null;
                    if (!IsDisposed) RefreshButtons();
                }
                request.Dispose();
            }
        }

        private static int ChooseVoice(VoiceInfo[] installed, string language)
        {
            int match = Array.FindIndex(installed, item => string.Equals(item.Culture.Name, language, StringComparison.OrdinalIgnoreCase));
            if (match >= 0) return match;
            string primary = (language ?? CultureInfo.CurrentUICulture.Name).Split('-')[0];
            match = Array.FindIndex(installed, item => string.Equals(item.Culture.TwoLetterISOLanguageName, primary, StringComparison.OrdinalIgnoreCase));
            return match < 0 ? 0 : match;
        }

        private string ReadyStatus()
        {
            if (string.IsNullOrWhiteSpace(preview.Text)) return "No supported tagged text or descriptions were recovered for this selection.";
            string length = preview.Truncated ? "Preview limited to the first 24,000 characters. " : "";
            return length + (unavailable ?? "Ready. Play uses the selected Windows voice.");
        }

        private void RefreshButtons()
        {
            bool playing = active != null;
            scope.Enabled = !playing;
            voices.Enabled = !playing && unavailable == null && voices.Items.Count != 0;
            play.Enabled = !playing && pending == null && unavailable == null && voices.SelectedItem is VoiceInfo &&
                preview != null && !string.IsNullOrWhiteSpace(preview.Text);
            pause.Enabled = stop.Enabled = playing && !stopping;
            pause.Text = paused ? "&Resume" : "Pa&use";
        }

        private void Play()
        {
            if (!play.Enabled) return;
            try
            {
                speech.SelectVoice(((VoiceInfo)voices.SelectedItem).Name);
                if (waveOutput == null) speech.SetOutputToDefaultAudioDevice();
                active = speech.SpeakAsync(preview.Text);
                status.Text = "Playing tagged text.";
            }
            catch (Exception error) { status.Text = "Playback could not start. " + error.Message; }
            RefreshButtons();
        }

        private void PauseOrResume()
        {
            if (!pause.Enabled) return;
            try
            {
                if (paused) speech.Resume(); else speech.Pause();
                paused = !paused;
                status.Text = paused ? "Paused." : "Playing tagged text.";
            }
            catch (Exception error) { status.Text = error.Message; }
            RefreshButtons();
        }

        private void Stop()
        {
            if (!stop.Enabled) return;
            try
            {
                speech.SpeakAsyncCancelAll();
                if (speech.State == SynthesizerState.Paused) speech.Resume();
                stopping = true;
                paused = false;
                status.Text = "Stopping playback…";
            }
            catch (Exception error) { status.Text = error.Message; }
            RefreshButtons();
        }

        private void Finished(object sender, SpeakCompletedEventArgs args)
        {
            if (!IsHandleCreated || IsDisposed) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (IsDisposed || active != args.Prompt) return;
                    bool cancelled = stopping || args.Cancelled || args.Error is OperationCanceledException;
                    active = null;
                    paused = stopping = false;
                    status.Text = cancelled ? "Playback stopped." : args.Error != null ?
                        "Playback ended with an error. " + args.Error.Message : "Playback finished.";
                    RefreshButtons();
                }));
            }
            catch (InvalidOperationException) { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (pending != null) pending.Cancel();
                if (speech != null)
                {
                    speech.SpeakCompleted -= Finished;
                    if (active != null)
                    {
                        try
                        {
                            speech.SpeakAsyncCancelAll();
                            if (speech.State == SynthesizerState.Paused) speech.Resume();
                        }
                        catch (InvalidOperationException) { }
                    }
                    speech.Dispose();
                    speech = null;
                }
            }
            base.Dispose(disposing);
        }
    }
}
