using NAudio.Wave;
using NAudio.CoreAudioApi;
using NVorbis;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace FishingListener;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new ListenerForm());
    }
}

sealed class ListenerForm : Form
{
    private readonly MMDeviceEnumerator devices = new();
    private readonly ComboBox output = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 340, DropDownWidth = 500 };
    private readonly ComboBox captureProcess = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, DropDownWidth = 420 };
    private readonly Button learn = new() { Text = "Learn last splash", AutoSize = true, Enabled = false };
    private readonly Queue<AudioFrame> recentAudio = new();
    private AudioFrame[]? lastCleanSplash;
    private long lastCleanSplashAt;
    private long lastKeyPressAt;
    private int learnedCount;
    private readonly Button test = new() { Text = "Play test splash", AutoSize = true, Enabled = false };
    private WasapiPlayer? testPlayer;
    private RawSourceWaveStream? testStream;
    private volatile float audioPeak;
    private readonly ListBox clips = new() { Dock = DockStyle.Fill, SelectionMode = SelectionMode.MultiExtended };
    private readonly ComboBox key = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
    private readonly CheckBox ctrl = new() { Text = "Ctrl", AutoSize = true };
    private readonly CheckBox alt = new() { Text = "Alt", AutoSize = true };
    private readonly CheckBox shift = new() { Text = "Shift", AutoSize = true };
    private readonly CheckBox sendKey = new() { Text = "Enable automatic hotkeys", AutoSize = true, Checked = false };
    private readonly CheckBox biteChime = new() { Text = "Play bite chime", AutoSize = true, Checked = true };
    private readonly CheckBox logScores = new() { Text = "Log match scores", AutoSize = true };
    private readonly ScoreLog scoreLog = new();
    private readonly BiteChime chime = new();
    private readonly NumericUpDown castTimeout = new() { Minimum = 5, Maximum = 120, Value = 25, Width = 60 };
    private readonly System.Windows.Forms.Timer castWatch = new() { Interval = 20 };
    private Action? checkCast;
    private readonly NumericUpDown threshold = new() { Minimum = 40, Maximum = 99, Value = 76, Width = 60 };
    private readonly Label status = new() { AutoSize = true, Text = "Add one or more short bobber splash clips." };
    private readonly Label activity = new() { AutoSize = true };
    private readonly Button add = new() { Text = "Add audio clips…", AutoSize = true };
    private readonly Button remove = new() { Text = "Remove selected", AutoSize = true };
    private readonly Button start = new() { Text = "Start listening", AutoSize = true };
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 150 };
    private readonly NumericUpDown recastDelay = new() { Minimum = 0.5m, Maximum = 15, Value = 2, Increment = 0.25m, DecimalPlaces = 2, Width = 70 };
    private readonly NumericUpDown sessionMinutes = new() { Minimum = 0, Maximum = 240, Value = 45, Width = 60 };
    private readonly CheckBox portableSettings = new() { Text = "Portable settings", AutoSize = true };
    private bool loadingSettings;
    private const int MaxConsecutiveFailures = 5;
    private readonly System.Windows.Forms.Timer recast = new();
    private long recastAt;
    private readonly Label actionStatus = new() { AutoSize = true };
    private Action? pendingRecast;
    private IWaveIn? capture;
    private readonly Endpoint gameAudio = new(null, "World of Warcraft only", true);
    private int recentBestScore;
    private volatile int matches;
    private volatile string lastAction = "";
    private volatile bool armed;

    public ListenerForm()
    {
        Text = "Fishing Watch";
        using var iconStream = typeof(ListenerForm).Assembly.GetManifestResourceStream("FishingWatch.Icon")
            ?? throw new InvalidOperationException("The Fishing Watch icon resource is missing.");
        using var icon = new Icon(iconStream);
        Icon = (Icon)icon.Clone();
        Font = new Font("Segoe UI", 10);
        BackColor = HarborTheme.Background;
        ForeColor = HarborTheme.Text;
        ClientSize = new Size(850, 690);
        MinimumSize = new Size(825, 700);
        StartPosition = FormStartPosition.CenterScreen;

        var layout = new TableLayoutPanel { ColumnCount = 2, RowCount = 3, Padding = new Padding(18), Dock = DockStyle.Fill };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 57));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 120));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 117));

        var banner = new HarborBanner { Margin = new Padding(0, 0, 0, 14) };
        layout.Controls.Add(banner, 0, 0);
        layout.SetColumnSpan(banner, 2);

        var setup = Card(10, new Padding(0, 0, 7, 14));
        setup.Controls.Add(Heading("Listener settings"), 0, 0);
        setup.Controls.Add(Caption("Playback device"), 0, 1);
        setup.Controls.Add(output, 0, 2);
        setup.Controls.Add(Row(Caption("Capture process"), captureProcess), 0, 3);
        setup.Controls.Add(Row(Caption("Hotkey"), key, ctrl, alt, shift), 0, 4);
        setup.Controls.Add(Row(biteChime, sendKey), 0, 5);
        setup.Controls.Add(Row(Caption("Required match (%)"), threshold, logScores), 0, 6);
        setup.Controls.Add(Row(Caption("Recast delay (s)"), recastDelay, Caption("Retry after (s)"), castTimeout), 0, 7);
        setup.Controls.Add(Row(Caption("Session cap (min)"), sessionMinutes, Caption("0 = no cap"), portableSettings), 0, 8);
        setup.Controls.Add(Row(start, test), 0, 9);
        layout.Controls.Add(setup, 0, 1);

        var samples = Card(4, new Padding(7, 0, 0, 14), stretchRow: 1);
        samples.Controls.Add(Heading("Bite sounds"), 0, 0);
        samples.Controls.Add(clips, 0, 1);
        samples.Controls.Add(Row(add, remove), 0, 2);
        samples.Controls.Add(Row(learn), 0, 3);
        layout.Controls.Add(samples, 1, 1);

        var monitor = Card(4, Padding.Empty);
        monitor.Controls.Add(MonitorHeader(), 0, 0);
        monitor.Controls.Add(status, 0, 1);
        monitor.Controls.Add(activity, 0, 2);
        monitor.Controls.Add(actionStatus, 0, 3);
        status.ForeColor = HarborTheme.Muted;
        actionStatus.ForeColor = HarborTheme.Accent;
        activity.Text = "Audio idle   •   Best match —   •   Detections 0";
        layout.Controls.Add(monitor, 0, 2);
        layout.SetColumnSpan(monitor, 2);

        Controls.Add(layout);
        HarborTheme.Apply(layout, start);
        for (int value = (int)Keys.A; value <= (int)Keys.Z; value++)
            key.Items.Add((Keys)value);
        for (int value = (int)Keys.D0; value <= (int)Keys.D9; value++)
            key.Items.Add((Keys)value);
        for (int value = (int)Keys.F1; value <= (int)Keys.F12; value++)
            key.Items.Add((Keys)value);
        key.Items.AddRange([Keys.Space, Keys.Tab, Keys.Enter, Keys.Oemtilde, Keys.OemMinus, Keys.Oemplus]);
        key.SelectedItem = Keys.F;
        clips.DisplayMember = nameof(Sample.Name);
        LoadSamples(Directory.GetFiles(AppContext.BaseDirectory, "FishingBobber_ver2_*.ogg")
            .Concat(Directory.GetFiles(AppContext.BaseDirectory, "FishBite.ogg"))
            .Order());

        RefreshDevices();
        LoadSettings();
        RefreshCaptureProcesses();
        UpdateCaptureProcessEnabled();
        output.DropDown += (_, _) => RefreshDevices();
        output.SelectedIndexChanged += (_, _) =>
        {
            UpdateCaptureProcessEnabled();
            if (!loadingSettings)
                SaveSettings();
        };
        captureProcess.DropDown += (_, _) => RefreshCaptureProcesses();
        captureProcess.SelectedIndexChanged += (_, _) =>
        {
            if (!loadingSettings)
                SaveSettings();
        };
        test.Click += (_, _) => PlayTestSplash();
        learn.Click += (_, _) => LearnSplash();
        add.Click += (_, _) => AddSamples();
        remove.Click += (_, _) =>
        {
            foreach (var item in clips.SelectedItems.Cast<Sample>().ToArray())
                clips.Items.Remove(item);
            SaveSettings();
        };
        portableSettings.CheckedChanged += (_, _) =>
        {
            if (!loadingSettings)
                SaveSettings();
        };
        logScores.CheckedChanged += (_, _) =>
        {
            if (logScores.Checked)
                scoreLog.Attach(WatchSettings.ScoreLogPath(portableSettings.Checked));
            else
                scoreLog.Detach();
            if (!loadingSettings)
                SaveSettings();
        };
        start.Click += (_, _) =>
        {
            if (capture is null)
                StartListening();
            else
                StopListening("Stopped.");
        };
        castWatch.Tick += (_, _) => checkCast?.Invoke();
        recast.Tick += (_, _) =>
        {
            recast.Stop();
            var action = pendingRecast;
            pendingRecast = null;
            action?.Invoke();
        };
        refresh.Tick += (_, _) =>
        {
            int db = (int)Math.Round(20 * Math.Log10(Math.Max(audioPeak, 0.0001f)));
            float recentBest = Interlocked.Exchange(ref recentBestScore, 0) / 10000f;
            activity.Text = $"Audio {db} dBFS  •  Recent match {recentBest:P0}  •  Detections {matches}";
            double seconds = Math.Max(0, recastAt - Environment.TickCount64) / 1000.0;
            actionStatus.Text = pendingRecast is null ? lastAction : $"{lastAction} Recast in {seconds:F1}s.";
            audioPeak *= 0.8f;
            UpdateSessionClock();
            scoreLog.FlushIfDue();
        };
        recover.Tick += (_, _) => OnRecoverTick();
    }

    private static TableLayoutPanel Card(int rows, Padding margin, int stretchRow = -1)
    {
        var card = new TableLayoutPanel
        {
            ColumnCount = 1, RowCount = rows, Dock = DockStyle.Fill,
            Margin = margin, Padding = new Padding(13, 9, 13, 9), BackColor = HarborTheme.Panel
        };
        for (int row = 0; row < rows; row++)
            card.RowStyles.Add(new RowStyle(row == stretchRow ? SizeType.Percent : SizeType.AutoSize, row == stretchRow ? 100 : 0));
        card.Paint += (_, args) =>
        {
            using var border = new Pen(HarborTheme.Border);
            args.Graphics.DrawRectangle(border, 0, 0, card.Width - 1, card.Height - 1);
        };
        return card;
    }

    private static Label Heading(string text) => new()
    {
        Text = text, AutoSize = true, ForeColor = HarborTheme.Gold,
        Font = new Font("Georgia", 14, FontStyle.Bold), Margin = new Padding(3, 0, 3, 5)
    };

    private const string TipUrl = "https://ko-fi.com/darksiderdev";

    // Heading plus a quiet tip link. The link only opens the browser when clicked; nothing is fetched or opened otherwise.
    private static TableLayoutPanel MonitorHeader()
    {
        var header = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(Heading("Listener activity"), 0, 0);
        var tip = new LinkLabel
        {
            Text = "Tip on Ko-fi", AutoSize = true, Anchor = AnchorStyles.Right | AnchorStyles.Top,
            Margin = new Padding(3, 4, 3, 0), TabStop = false,
            Font = new Font("Segoe UI", 9), LinkBehavior = LinkBehavior.HoverUnderline,
            LinkColor = HarborTheme.Muted, ActiveLinkColor = HarborTheme.Gold, VisitedLinkColor = HarborTheme.Muted
        };
        tip.LinkClicked += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(TipUrl) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        };
        header.Controls.Add(tip, 1, 0);
        return header;
    }

    private static Label Caption(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left };

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoSize = true };
        foreach (var control in controls)
        {
            control.Anchor = AnchorStyles.Left;
            row.Controls.Add(control);
        }
        return row;
    }

    private void AddSamples()
    {
        using var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Filter = "Audio clips (*.ogg;*.mp3;*.wav)|*.ogg;*.mp3;*.wav"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        LoadSamples(dialog.FileNames);
    }

    private void LoadSamples(IEnumerable<string> paths)
    {
        var errors = new List<string>();
        foreach (string path in paths)
        {
            if (clips.Items.Cast<Sample>().Any(sample => string.Equals(sample.Path, path, StringComparison.OrdinalIgnoreCase)))
                continue;
            try
            {
                clips.Items.Add(new Sample(path, Fingerprint.Load(path)));
            }
            catch (Exception error)
            {
                errors.Add($"{Path.GetFileName(path)} — {error.Message}");
            }
        }
        status.Text = $"{clips.Items.Count} sample(s) loaded.";
        if (errors.Count > 0)
            MessageBox.Show(this, string.Join(Environment.NewLine, errors), "Couldn't load some clips");
        if (!loadingSettings)
            SaveSettings();
    }

    private void RefreshDevices()
    {
        var selected = output.SelectedItem as Endpoint;
        bool isolated = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348);
        output.Items.Clear();
        if (isolated)
            output.Items.Add(gameAudio);
        output.Items.Add(new Endpoint(null, "Windows default"));
        try
        {
            foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (device)
                    output.Items.Add(new Endpoint(device.ID, device.FriendlyName));
            }
        }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            status.Text = $"Couldn't list playback devices. {error.Message}";
        }
        output.SelectedItem = output.Items.Cast<Endpoint>().FirstOrDefault(item => item == selected) ?? output.Items[0];
    }

    private MMDevice OpenOutput()
    {
        string? id = (output.SelectedItem as Endpoint)?.Id;
        return id is null ? devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia) : devices.GetDevice(id);
    }

    private void PlayTestSplash()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "FishingBobber_ver2_1.ogg");
        if (capture is null || captureDevice is null || sendKey.Checked || !File.Exists(path))
            return;

        StopTestSplash();
        try
        {
            using var reader = new VorbisReader(path);
            using var bytes = new MemoryStream();
            var samples = new float[4096];
            var buffer = new byte[samples.Length * sizeof(float)];
            int count;
            while ((count = reader.ReadSamples(samples, 0, samples.Length)) > 0)
            {
                int length = count * sizeof(float);
                Buffer.BlockCopy(samples, 0, buffer, 0, length);
                bytes.Write(buffer, 0, length);
            }
            var format = WaveFormat.CreateIeeeFloatWaveFormat(reader.SampleRate, reader.Channels);
            testStream = new RawSourceWaveStream(new MemoryStream(bytes.ToArray()), format);
            testPlayer = new WasapiPlayerBuilder()
                .WithDevice(captureDevice)
                .WithSharedMode()
                .WithPollingSync()
                .WithLatency(100)
                .Build();
            testPlayer.Init(testStream);
            testPlayer.Play();
        }
        catch (Exception error)
        {
            StopTestSplash();
            lastAction = $"Test playback failed. {error.Message}";
        }
    }

    private void StopTestSplash()
    {
        testPlayer?.Dispose();
        testPlayer = null;
        testStream?.Dispose();
        testStream = null;
    }

    private readonly record struct AudioFrame(float[] Spectrum, float Level, float[] Hop, bool KeyPress);

    private void MarkKeyPress() => lastKeyPressAt = Environment.TickCount64;

    private void LearnSplash()
    {
        if (!TryGetLearnableFrames(out var frames, out int from, out int to, out string error))
        {
            status.Text = error;
            return;
        }
        try
        {
            var sample = Fingerprint.FromRecentSplash(frames.Select(frame => (frame.Spectrum, frame.Level)).ToArray());
            int audioFrom = Math.Max(0, from - 2);
            var hops = frames.Skip(audioFrom).Take(to - audioFrom + 1).SelectMany(frame => frame.Hop).ToArray();
            string path = SaveLearnedClip(hops);
            clips.Items.Add(new Sample(path, sample));
            listen?.Matcher.AddTemplate(sample, Sample.SourceOf(path));
            if (!loadingSettings)
                SaveSettings();
            string name = Path.GetFileName(path);
            status.Text = listen is not null
                ? $"{name} saved and added to the live matcher."
                : $"{name} saved.";
        }
        catch (Exception failed) when (failed is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            status.Text = failed.Message;
        }
    }

    private bool TryGetLearnableFrames(out AudioFrame[] frames, out int from, out int to, out string error)
    {
        AudioFrame[] recent;
        lock (recentAudio)
            recent = recentAudio.ToArray();

        if (Fingerprint.TryFindSplash(recent.Select(frame => frame.Level).ToArray(), out from, out to, out error)
            && !RangeHasKeyPress(recent, from, to))
        {
            frames = recent;
            return true;
        }

        if (lastCleanSplash is { Length: > 0 }
            && Environment.TickCount64 - lastCleanSplashAt <= 4000
            && Fingerprint.TryFindSplash(lastCleanSplash.Select(frame => frame.Level).ToArray(), out from, out to, out _)
            && !RangeHasKeyPress(lastCleanSplash, from, to))
        {
            frames = lastCleanSplash;
            error = "";
            return true;
        }

        frames = recent;
        from = to = 0;
        if (recent.Any(frame => frame.KeyPress) || (lastKeyPressAt != 0 && Environment.TickCount64 - lastKeyPressAt < 800))
            error = "Couldn't learn: the recent audio includes a key press. Try the next bite, or turn hotkeys off.";
        return false;
    }

    private static bool RangeHasKeyPress(AudioFrame[] frames, int from, int to)
    {
        for (int i = from; i <= to; i++)
            if (frames[i].KeyPress)
                return true;
        return false;
    }

    private string SaveLearnedClip(float[] samples)
    {
        string dir = WatchSettings.ClipsDirectory(portableSettings.Checked);
        Directory.CreateDirectory(dir);
        SyncLearnedCount();
        int n = learnedCount + 1;
        string path;
        do
        {
            path = Path.Combine(dir, $"learned-splash-{n:000}.wav");
            n++;
        }
        while (File.Exists(path));
        WriteMonoWav(path, samples, SpectrumAnalyzer.SampleRate);
        learnedCount = n - 1;
        return path;
    }

    private void SyncLearnedCount()
    {
        int max = 0;
        foreach (var sample in clips.Items.Cast<Sample>())
        {
            string name = Path.GetFileNameWithoutExtension(sample.Path);
            const string prefix = "learned-splash-";
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(name[prefix.Length..], out int value))
                max = Math.Max(max, value);
        }
        learnedCount = Math.Max(learnedCount, max);
    }

    private static void WriteMonoWav(string path, float[] samples, int sampleRate)
    {
        var format = new WaveFormat(sampleRate, 16, 1);
        using var writer = new WaveFileWriter(path, format);
        var bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            short value = (short)Math.Clamp((int)Math.Round(samples[i] * 32767f), short.MinValue, short.MaxValue);
            bytes[i * 2] = (byte)value;
            bytes[i * 2 + 1] = (byte)(value >> 8);
        }
        writer.Write(bytes, 0, bytes.Length);
    }

    private MMDevice? captureDevice;
    private ListenState? listen;
    private readonly System.Windows.Forms.Timer recover = new();
    private bool stopping;
    private bool pressInFlight;
    private CancellationTokenSource pressCancel = new();

    private sealed class ListenState
    {
        public required Matcher Matcher;
        public Keys Hotkey;
        public bool UseCtrl, UseAlt, UseShift, Press, GameOnly;
        public string? PreferredProcess;
        public long RetryMs;
        public required BiteGate Gate;
        public nint CastWindow;
        public long RetryAt;
        public bool WasDown;
        public IWaveIn? Current;
        public int RecoverAttempt;
        public bool Paused;
        public long FrozenRetryRemaining = -1;
        public int FrozenRecastRemaining;
        public bool RecastWasPending;
        public bool TimersFrozen;
        public bool InBreak;
        public long BreakUntil;
        public long SessionStarted;
        public int ConsecutiveKeyFailures;
    }

    private void StartListening()
    {
        if (clips.Items.Count == 0)
        {
            status.Text = "Add a bobber splash clip first.";
            return;
        }

        bool gameOnly = (output.SelectedItem as Endpoint)?.GameOnly == true;
        string? preferredProcess = SelectedCaptureProcessName();
        if (gameOnly && FindCaptureProcessId(preferredProcess) is null)
        {
            status.Text = preferredProcess is null
                ? "Open WoW, or pick a running process under Capture process, then start listening. For the test splash, choose a playback device."
                : $"{preferredProcess} isn't running. Open it, or pick another process, then start listening.";
            return;
        }

        stopping = false;
        pressCancel.Cancel();
        pressCancel.Dispose();
        pressCancel = new CancellationTokenSource();
        pressInFlight = false;
        try
        {
            bool press = sendKey.Checked;
            listen = new ListenState
            {
                Matcher = new Matcher(clips.Items.Cast<Sample>().Select(sample => (sample.Fingerprint, sample.Source))),
                Hotkey = (Keys)key.SelectedItem!,
                UseCtrl = ctrl.Checked,
                UseAlt = alt.Checked,
                UseShift = shift.Checked,
                Press = press,
                GameOnly = gameOnly,
                PreferredProcess = preferredProcess,
                RetryMs = (long)castTimeout.Value * 1000,
                Gate = new BiteGate((float)threshold.Value / 100),
                WasDown = Hotkey.IsDown((Keys)key.SelectedItem!)
            };
            recast.Interval = (int)(recastDelay.Value * 1000);
            listen.SessionStarted = Environment.TickCount64;
            Interlocked.Exchange(ref recentBestScore, 0);
            audioPeak = 0;
            matches = 0;
            lastAction = "";
            actionStatus.Text = "";
            lock (recentAudio)
                recentAudio.Clear();
            lastCleanSplash = null;
            lastCleanSplashAt = 0;
            lastKeyPressAt = 0;

            StartCapture();
            armed = true;
            SetListening(true);
            if (logScores.Checked)
                scoreLog.Attach(WatchSettings.ScoreLogPath(portableSettings.Checked));
            refresh.Start();
            if (press)
            {
                castWatch.Start();
                if (Hotkey.FocusedWowWindow(listen.PreferredProcess) == 0)
                    EnterPause("Paused: focus the WoW window to send keys. Fishing Watch will not steal focus.");
            }
            if (!listen.Paused)
                status.Text = ListenStatus("listening");
        }
        catch (Exception error)
        {
            stopping = true;
            armed = false;
            listen = null;
            TearDownCapture();
            SetListening(false);
            status.Text = "Couldn't start playback capture.";
            MessageBox.Show(this, error.Message, "Playback capture");
        }
    }

    private string ListenStatus(string phase)
    {
        if (listen is null)
            return phase;
        string mode = listen.GameOnly
            ? (listen.PreferredProcess is null ? "WoW only" : listen.PreferredProcess)
            : "playback device";
        string keys = listen.Press ? "hotkey enabled" : "detection only";
        return phase == "listening"
            ? $"Listening to {mode} • {keys}"
            : $"Listening to {mode} • {keys} • {phase}";
    }

    private void StartCapture()
    {
        if (listen is null)
            throw new InvalidOperationException("The listener is not running.");

        IWaveIn session;
        if (listen.GameOnly)
        {
            int? gameId = FindCaptureProcessId(listen.PreferredProcess);
            if (gameId is null)
            {
                string waiting = listen.PreferredProcess is null
                    ? "Waiting for World of Warcraft to return."
                    : $"Waiting for {listen.PreferredProcess} to return.";
                throw new InvalidOperationException(waiting);
            }
            session = new ProcessAudioCapture(gameId.Value);
        }
        else
        {
            captureDevice = OpenOutput();
            session = new LoopbackCapture(captureDevice);
        }

        var format = session.WaveFormat;
        var decoder = new LoopbackSamples(format);
        listen.Current = session;
        var current = session;
        var state = listen;
        SpectrumAnalyzer? analyzer = null;
        analyzer = new SpectrumAnalyzer(format.SampleRate, (spectrum, level) =>
        {
            if (!armed || !ReferenceEquals(listen, state) || !ReferenceEquals(state.Current, current))
                return;
            if (state.GameOnly)
            {
                var hop = analyzer!.LastHop is { Length: > 0 } samples ? (float[])samples.Clone() : [];
                bool keyPress = lastKeyPressAt != 0 && Environment.TickCount64 - lastKeyPressAt < 800;
                lock (recentAudio)
                {
                    if (recentAudio.Count == 200)
                        recentAudio.Dequeue();
                    recentAudio.Enqueue(new AudioFrame(spectrum, level, hop, keyPress));
                }
            }
            float score = state.Matcher.Add(spectrum, level, out string? source);
            int scaledScore = (int)(Math.Clamp(score, 0f, 1f) * 10000);
            int previous = Volatile.Read(ref recentBestScore);
            while (scaledScore > previous)
            {
                int observed = Interlocked.CompareExchange(ref recentBestScore, scaledScore, previous);
                if (observed == previous)
                    break;
                previous = observed;
            }
            bool accepted = state.Gate.Accept(score, Environment.TickCount64);
            if (logScores.Checked)
                scoreLog.Record(score, accepted, source);
            if (!accepted)
                return;
            if (state.GameOnly)
            {
                lock (recentAudio)
                    lastCleanSplash = recentAudio.ToArray();
                lastCleanSplashAt = Environment.TickCount64;
            }
            matches++;
            BeginInvoke(async () =>
            {
                if (!ReferenceEquals(capture, current) || listen is null)
                    return;
                if (biteChime.Checked)
                {
                    try { chime.Play(); }
                    catch (InvalidOperationException)
                    {
                        lastAction = "Could not play the bite chime.";
                    }
                }
                if (!state.Press || KeysBlocked(state) || pendingRecast is not null)
                    return;
                var (window, message) = await SendFishingKeyAsync(state, react: true);
                if (!ReferenceEquals(capture, current) || listen is null)
                    return;
                lastAction = window != 0 ? $"Reel-in key sent ({state.Hotkey})." : $"Reel-in skipped. {message}";
                NoteKeyResult(window, message);
                if (window == 0)
                    return;
                state.RetryAt = 0;
                pendingRecast = () =>
                {
                    if (listen is null || KeysBlocked(listen))
                        return;
                    _ = RecastAfterBiteAsync(state, window);
                };
                ScheduleRecast();
            });
        });
        session.DataAvailable += (_, data) =>
        {
            if (!ReferenceEquals(listen, state) || !ReferenceEquals(state.Current, current))
                return;
            if (state.RecoverAttempt > 0)
                state.RecoverAttempt = 0;
            float peak = decoder.Feed(data.Buffer, data.BytesRecorded, analyzer);
            audioPeak = Math.Max(audioPeak, peak);
        };
        session.RecordingStopped += (_, data) =>
        {
            if (!IsHandleCreated || IsDisposed)
                return;
            BeginInvoke(() =>
            {
                if (stopping || !ReferenceEquals(capture, current))
                    return;
                BeginRecover(data.Exception?.Message ?? "Playback capture ended.");
            });
        };

        if (state.Press)
        {
            checkCast = () =>
            {
                if (listen is null)
                    return;
                UpdateFocusPause();
                if (KeysBlocked(state))
                    return;
                bool down = Hotkey.IsDown(state.Hotkey);
                bool manualPress = down && !state.WasDown;
                state.WasDown = down;

                if (manualPress && Hotkey.ModifiersMatch(state.UseCtrl, state.UseAlt, state.UseShift))
                {
                    MarkKeyPress();
                    nint window = Hotkey.FocusedWowWindow(state.PreferredProcess);
                    if (window != 0)
                    {
                        recast.Stop();
                        pendingRecast = null;
                        state.CastWindow = window;
                        state.RetryAt = NextRetryAt();
                        lastAction = "Cast timer started.";
                    }
                }

                if (pressInFlight || state.RetryAt == 0 || Environment.TickCount64 < state.RetryAt)
                    return;
                state.RetryAt = Environment.TickCount64 + 60_000;
                _ = RetryCastAsync(state);
            };
        }

        capture = session;
        session.StartRecording();
    }

    private void BeginRecover(string reason)
    {
        if (stopping || listen is null)
            return;
        recover.Stop();
        TearDownCapture();
        listen.RecoverAttempt = Math.Max(1, listen.RecoverAttempt + 1);
        if (listen.RecoverAttempt >= MaxConsecutiveFailures)
        {
            HardStop($"Stopping after {MaxConsecutiveFailures} failed capture recoveries. {reason}");
            return;
        }
        int delay = Math.Min(16_000, 1_000 * (1 << Math.Min(listen.RecoverAttempt - 1, 4)));
        recover.Interval = delay;
        lastAction = $"Capture lost. Retrying in {delay / 1000}s.";
        status.Text = $"{reason} Reconnecting in {delay / 1000}s…";
        recover.Start();
    }

    private void OnRecoverTick()
    {
        recover.Stop();
        if (stopping || listen is null)
            return;
        try
        {
            StartCapture();
            status.Text = ListenStatus("reconnected");
            lastAction = "Capture reconnected.";
        }
        catch (Exception error)
        {
            BeginRecover(error.Message);
        }
    }

    private static bool KeysBlocked(ListenState state) => state.Paused || state.InBreak;

    private void UpdateFocusPause()
    {
        if (listen is null || !listen.Press)
            return;
        bool focused = Hotkey.FocusedWowWindow(listen.PreferredProcess) != 0;
        if (!focused && !listen.Paused)
            EnterPause("Paused: WoW isn't focused. Return to the game to resume. Keys will not be sent.");
        else if (focused && listen.Paused)
            LeavePause();
    }

    private void EnterPause(string message)
    {
        if (listen is null || listen.Paused)
            return;
        listen.Paused = true;
        FreezeAutomation();
        NotifyUser(message);
    }

    private void LeavePause()
    {
        if (listen is null || !listen.Paused)
            return;
        listen.Paused = false;
        if (listen.InBreak)
        {
            NotifyUser("WoW is focused again. Still on a session break.", playChime: false);
            return;
        }
        ThawAutomation();
        NotifyUser("Resumed. WoW is focused again.");
    }

    private void FreezeAutomation()
    {
        if (listen is null || listen.TimersFrozen)
            return;
        long now = Environment.TickCount64;
        listen.TimersFrozen = true;
        listen.FrozenRetryRemaining = listen.RetryAt == 0 ? -1 : Math.Max(0, listen.RetryAt - now);
        listen.RetryAt = 0;
        if (pendingRecast is not null)
        {
            listen.RecastWasPending = true;
            listen.FrozenRecastRemaining = (int)Math.Max(0, recastAt - now);
            recast.Stop();
        }
        else
            listen.RecastWasPending = false;
    }

    private void ThawAutomation()
    {
        if (listen is null || !listen.TimersFrozen)
            return;
        long now = Environment.TickCount64;
        listen.TimersFrozen = false;
        if (listen.FrozenRetryRemaining >= 0)
            listen.RetryAt = now + listen.FrozenRetryRemaining;
        listen.FrozenRetryRemaining = -1;
        if (listen.RecastWasPending && pendingRecast is not null)
        {
            recast.Interval = Math.Max(1, listen.FrozenRecastRemaining);
            recastAt = now + recast.Interval;
            recast.Start();
            listen.RecastWasPending = false;
        }
    }

    private void UpdateSessionClock()
    {
        if (listen is null || !listen.Press)
            return;
        long now = Environment.TickCount64;
        if (listen.InBreak)
        {
            if (now >= listen.BreakUntil)
                EndBreak();
            else if (!listen.Paused)
            {
                double minutes = Math.Max(0, listen.BreakUntil - now) / 60000.0;
                status.Text = $"Session break. Hotkeys resume in {minutes:F1} min.";
            }
            return;
        }
        int capMs = (int)sessionMinutes.Value * 60_000;
        if (capMs > 0 && now - listen.SessionStarted >= capMs)
            StartBreak();
    }

    private void StartBreak()
    {
        if (listen is null || listen.InBreak)
            return;
        int breakMs = Random.Shared.Next(5 * 60_000, 15 * 60_000 + 1);
        listen.InBreak = true;
        listen.BreakUntil = Environment.TickCount64 + breakMs;
        FreezeAutomation();
        NotifyUser($"Session cap reached. Breaking for {Math.Max(1, breakMs / 60_000)} min, then hotkeys can resume.");
    }

    private void EndBreak()
    {
        if (listen is null)
            return;
        listen.InBreak = false;
        listen.SessionStarted = Environment.TickCount64;
        if (listen.Paused)
        {
            NotifyUser("Break over. Focus the WoW window to resume.");
            return;
        }
        ThawAutomation();
        if (listen.RetryAt == 0 && pendingRecast is null)
            listen.RetryAt = Environment.TickCount64;
        NotifyUser("Break over. Session resumed.");
    }

    private void NoteKeyResult(nint window, string message)
    {
        if (listen is null)
            return;
        if (window != 0)
        {
            listen.ConsecutiveKeyFailures = 0;
            return;
        }
        if (message.Contains("focus", StringComparison.OrdinalIgnoreCase)
            || message.Contains("canceled", StringComparison.OrdinalIgnoreCase)
            || message.Contains("already in progress", StringComparison.OrdinalIgnoreCase))
            return;
        listen.ConsecutiveKeyFailures++;
        if (listen.ConsecutiveKeyFailures >= MaxConsecutiveFailures)
            HardStop($"Stopping after {MaxConsecutiveFailures} failed key presses. {message}");
    }

    private void HardStop(string message)
    {
        NotifyUser(message);
        StopListening(message);
    }

    private static int ReactionDelayMs() => Random.Shared.Next(150, 401);

    private static int KeyHoldMs() => Random.Shared.Next(40, 91);

    private static int Jittered(int milliseconds)
    {
        double percent = 0.15 + Random.Shared.NextDouble() * 0.10;
        double sign = Random.Shared.Next(2) == 0 ? -1 : 1;
        return Math.Max(1, (int)Math.Round(milliseconds * (1 + sign * percent)));
    }

    private int NextRecastDelayMs() => Jittered((int)(recastDelay.Value * 1000));

    private long NextRetryAt() => Environment.TickCount64 + Jittered((int)(listen?.RetryMs ?? 0));

    private void ScheduleRecast()
    {
        recast.Interval = NextRecastDelayMs();
        recastAt = Environment.TickCount64 + recast.Interval;
        recast.Start();
    }

    private async Task<(nint Window, string Message)> SendFishingKeyAsync(ListenState state, nint expected = 0, bool react = false)
    {
        if (pressInFlight)
            return (0, "A key press is already in progress.");
        pressInFlight = true;
        try
        {
            if (react)
                await Task.Delay(ReactionDelayMs(), pressCancel.Token);
            if (IsDisposed || stopping || listen is null || KeysBlocked(state))
                return (0, "Key press canceled.");
            MarkKeyPress();
            return await Hotkey.PressInWowAsync(
                state.Hotkey, state.UseCtrl, state.UseAlt, state.UseShift, KeyHoldMs(), expected, pressCancel.Token, state.PreferredProcess);
        }
        catch (OperationCanceledException)
        {
            return (0, "Key press canceled.");
        }
        finally
        {
            pressInFlight = false;
        }
    }

    private async Task RecastAfterBiteAsync(ListenState state, nint window)
    {
        var (recastWindow, result) = await SendFishingKeyAsync(state, window);
        if (listen is null)
            return;
        lastAction = recastWindow != 0 ? $"Recast key sent ({state.Hotkey})." : $"Recast did not send. {result}";
        NoteKeyResult(recastWindow, result);
        if (recastWindow != 0)
        {
            state.CastWindow = recastWindow;
            state.RetryAt = NextRetryAt();
        }
    }

    private async Task RetryCastAsync(ListenState state)
    {
        var (target, result) = await SendFishingKeyAsync(state, state.CastWindow);
        if (listen is null)
            return;
        state.RetryAt = target != 0 ? NextRetryAt() : 0;
        lastAction = target != 0 ? $"Retried cast with {state.Hotkey}." : result;
        NoteKeyResult(target, result);
    }

    private void NotifyUser(string message, bool playChime = true)
    {
        lastAction = message;
        status.Text = message;
        if (!playChime)
            return;
        try { chime.Play(); }
        catch (InvalidOperationException)
        {
            // The chime is best-effort notification.
        }
    }

    private void TearDownCapture()
    {
        var previous = capture;
        capture = null;
        if (listen is not null)
            listen.Current = null;
        if (previous is not null)
        {
            try
            {
                previous.StopRecording();
                previous.Dispose();
            }
            catch (Exception)
            {
                // The capture worker may already have exited.
            }
        }
        captureDevice?.Dispose();
        captureDevice = null;
    }

    private void StopListening(string message)
    {
        stopping = true;
        armed = false;
        try { pressCancel.Cancel(); }
        catch (ObjectDisposedException) { }
        recover.Stop();
        listen = null;
        StopTestSplash();
        TearDownCapture();
        recast.Stop();
        pendingRecast = null;
        castWatch.Stop();
        checkCast = null;
        refresh.Stop();
        scoreLog.Flush();
        SetListening(false);
        status.Text = message;
    }

    private void SetListening(bool listening)
    {
        foreach (Control control in new Control[] { add, remove, clips, key, ctrl, alt, shift, sendKey, threshold, output, captureProcess, castTimeout, recastDelay, sessionMinutes })
            control.Enabled = !listening;
        learn.Enabled = listening && (output.SelectedItem as Endpoint)?.GameOnly == true;
        test.Enabled = listening && captureDevice is not null && !sendKey.Checked && File.Exists(Path.Combine(AppContext.BaseDirectory, "FishingBobber_ver2_1.ogg"));
        start.Text = listening ? "Stop listening" : "Start listening";
        UpdateCaptureProcessEnabled();
    }

    private sealed class WatchSettings
    {
        public bool Portable { get; set; }
        public bool GameOnly { get; set; }
        public bool WindowsDefault { get; set; }
        public string? DeviceId { get; set; }
        public string Hotkey { get; set; } = "F";
        public bool Ctrl { get; set; }
        public bool Alt { get; set; }
        public bool Shift { get; set; }
        public bool BiteChime { get; set; } = true;
        public decimal Threshold { get; set; } = 76;
        public decimal RecastDelay { get; set; } = 2;
        public decimal RetryAfter { get; set; } = 25;
        public decimal SessionMinutes { get; set; } = 45;
        public string? CaptureProcess { get; set; }
        public bool LogMatchScores { get; set; }
        public List<string> Clips { get; set; } = new();

        public static string PathFor(bool portable)
        {
            if (portable)
                return System.IO.Path.Combine(AppContext.BaseDirectory, "settings.json");
            string dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FishingWatch");
            Directory.CreateDirectory(dir);
            return System.IO.Path.Combine(dir, "settings.json");
        }

        public static string Locate()
        {
            string portable = PathFor(true);
            string marker = System.IO.Path.Combine(AppContext.BaseDirectory, "portable");
            if (File.Exists(portable) || File.Exists(marker))
                return portable;
            return PathFor(false);
        }

        public static string RootDirectory(bool portable)
        {
            if (portable)
                return AppContext.BaseDirectory;
            string dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FishingWatch");
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static string ClipsDirectory(bool portable) =>
            System.IO.Path.Combine(RootDirectory(portable), "clips");

        public static string ScoreLogPath(bool portable) =>
            System.IO.Path.Combine(RootDirectory(portable), "match-scores.log");
    }

    private static decimal Clamp(NumericUpDown control, decimal value) =>
        Math.Min(control.Maximum, Math.Max(control.Minimum, value));

    private void LoadSettings()
    {
        string path = WatchSettings.Locate();
        if (!File.Exists(path))
            return;
        loadingSettings = true;
        try
        {
            var settings = JsonSerializer.Deserialize<WatchSettings>(File.ReadAllText(path));
            if (settings is null)
                return;
            portableSettings.Checked = settings.Portable || path == WatchSettings.PathFor(true);
            ctrl.Checked = settings.Ctrl;
            alt.Checked = settings.Alt;
            shift.Checked = settings.Shift;
            biteChime.Checked = settings.BiteChime;
            sendKey.Checked = false;
            logScores.Checked = settings.LogMatchScores;
            threshold.Value = Clamp(threshold, settings.Threshold);
            recastDelay.Value = Clamp(recastDelay, settings.RecastDelay);
            castTimeout.Value = Clamp(castTimeout, settings.RetryAfter);
            sessionMinutes.Value = Clamp(sessionMinutes, settings.SessionMinutes);
            if (Enum.TryParse(settings.Hotkey, out Keys parsed) && key.Items.Contains(parsed))
                key.SelectedItem = parsed;
            if (settings.Clips.Count > 0)
                LoadSamples(settings.Clips.Where(File.Exists));
            RestoreDevice(settings);
            RestoreCaptureProcess(settings.CaptureProcess);
            SyncLearnedCount();
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            status.Text = $"Couldn't load saved settings. {error.Message}";
        }
        finally
        {
            loadingSettings = false;
        }
    }

    private void RestoreDevice(WatchSettings settings)
    {
        RefreshDevices();
        Endpoint? match = null;
        if (settings.GameOnly)
            match = output.Items.Cast<Endpoint>().FirstOrDefault(item => item.GameOnly);
        else if (!settings.WindowsDefault && settings.DeviceId is not null)
            match = output.Items.Cast<Endpoint>().FirstOrDefault(item => item.Id == settings.DeviceId);
        if (match is null && !settings.GameOnly)
            match = output.Items.Cast<Endpoint>().FirstOrDefault(item => item.Id is null && !item.GameOnly);
        if (match is not null)
            output.SelectedItem = match;
    }

    private void SaveSettings()
    {
        if (loadingSettings)
            return;
        try
        {
            var selected = output.SelectedItem as Endpoint;
            var settings = new WatchSettings
            {
                Portable = portableSettings.Checked,
                GameOnly = selected?.GameOnly == true,
                WindowsDefault = selected is { GameOnly: false, Id: null },
                DeviceId = selected?.Id,
                Hotkey = (key.SelectedItem as Keys?)?.ToString() ?? "F",
                Ctrl = ctrl.Checked,
                Alt = alt.Checked,
                Shift = shift.Checked,
                BiteChime = biteChime.Checked,
                LogMatchScores = logScores.Checked,
                Threshold = threshold.Value,
                RecastDelay = recastDelay.Value,
                RetryAfter = castTimeout.Value,
                SessionMinutes = sessionMinutes.Value,
                CaptureProcess = SelectedCaptureProcessName(),
                Clips = clips.Items.Cast<Sample>().Select(sample => sample.Path).Where(File.Exists).ToList()
            };
            string path = WatchSettings.PathFor(portableSettings.Checked);
            string? dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            lastAction = $"Couldn't save settings. {error.Message}";
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        SaveSettings();
        scoreLog.Flush();
        StopListening("Stopped.");
        chime.Dispose();
        devices.Dispose();
        recast.Dispose();
        castWatch.Dispose();
        refresh.Dispose();
        recover.Dispose();
        base.OnFormClosing(e);
    }

    private string? SelectedCaptureProcessName() => (captureProcess.SelectedItem as ProcessChoice)?.Name;

    private int? FindCaptureProcessId(string? preferredName) =>
        string.IsNullOrWhiteSpace(preferredName)
            ? Hotkey.FindWowProcessId()
            : Hotkey.FindProcessIdByName(preferredName);

    private void RestoreCaptureProcess(string? name) => RefreshCaptureProcesses(name);

    private void UpdateCaptureProcessEnabled()
    {
        bool gameOnly = (output.SelectedItem as Endpoint)?.GameOnly == true;
        captureProcess.Enabled = gameOnly && capture is null;
    }

    private void RefreshCaptureProcesses(string? prefer = null)
    {
        string? selected = prefer ?? SelectedCaptureProcessName();
        captureProcess.Items.Clear();
        captureProcess.Items.Add(ProcessChoice.Auto);
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string name in Hotkey.ListCaptureProcessNames())
            {
                running.Add(name);
                captureProcess.Items.Add(new ProcessChoice(name, name));
            }
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            status.Text = $"Couldn't list processes. {error.Message}";
        }
        if (!string.IsNullOrWhiteSpace(selected) && !running.Contains(selected))
            captureProcess.Items.Insert(1, new ProcessChoice(selected, $"{selected} (not running)"));

        if (!string.IsNullOrWhiteSpace(selected))
        {
            var match = captureProcess.Items.Cast<ProcessChoice>().FirstOrDefault(item =>
                string.Equals(item.Name, selected, StringComparison.OrdinalIgnoreCase));
            captureProcess.SelectedItem = match ?? ProcessChoice.Auto;
        }
        else
            captureProcess.SelectedItem = ProcessChoice.Auto;
    }

    private sealed record ProcessChoice(string? Name, string Label)
    {
        public static ProcessChoice Auto { get; } = new(null, "Auto (known WoW processes)");
        public override string ToString() => Label;
    }

    private sealed record Endpoint(string? Id, string Name, bool GameOnly = false)
    {
        public override string ToString() => Name;
    }

    private sealed record Sample(string Path, Fingerprint Fingerprint)
    {
        public string Name => System.IO.Path.GetFileName(Path);
        public string Source => SourceOf(Path);

        public static string SourceOf(string path)
        {
            string name = System.IO.Path.GetFileName(path);
            if (name.StartsWith("learned-splash-", StringComparison.OrdinalIgnoreCase))
                return "learned";
            if (name.StartsWith("FishingBobber_", StringComparison.OrdinalIgnoreCase)
                || name.Equals("FishBite.ogg", StringComparison.OrdinalIgnoreCase))
                return "official";
            return "added";
        }
    }
}

sealed class ScoreLog
{
    private const int Capacity = 2000;
    private readonly Queue<string> lines = new();
    private readonly object gate = new();
    private string? path;
    private bool pending;
    private long nextFlushAt;

    public void Attach(string file)
    {
        lock (gate)
        {
            path = file;
            if (lines.Count == 0 && File.Exists(file))
            {
                try
                {
                    foreach (string line in File.ReadLines(file))
                    {
                        if (lines.Count >= Capacity)
                            lines.Dequeue();
                        lines.Enqueue(line);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    public void Detach()
    {
        Flush();
        lock (gate)
            path = null;
    }

    public void Record(float score, bool detected, string? source)
    {
        string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
        string origin = string.IsNullOrEmpty(source) ? "-" : source;
        string flag = detected ? "detect" : "";
        string line = $"{stamp}	{score:F3}	{origin}	{flag}".TrimEnd('	');
        lock (gate)
        {
            if (path is null)
                return;
            if (lines.Count >= Capacity)
                lines.Dequeue();
            lines.Enqueue(line);
            pending = true;
        }
    }

    public void FlushIfDue()
    {
        if (Environment.TickCount64 < nextFlushAt)
            return;
        nextFlushAt = Environment.TickCount64 + 1000;
        Flush();
    }

    public void Flush()
    {
        string[] snapshot;
        string? file;
        lock (gate)
        {
            if (!pending || path is null)
                return;
            pending = false;
            snapshot = lines.ToArray();
            file = path;
        }
        try
        {
            string? dir = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllLines(file, snapshot);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }
}

sealed class LoopbackCapture : IWaveIn
{
    private readonly WasapiRecorder recorder;

    public LoopbackCapture(MMDevice device)
    {
        recorder = new WasapiRecorderBuilder()
            .WithDevice(device)
            .WithLoopbackCapture()
            .WithSharedMode()
            .Build();
        recorder.DataAvailable += (buffer, _, _, _) =>
        {
            var copy = buffer.ToArray();
            DataAvailable?.Invoke(this, new WaveInEventArgs(copy, copy.Length));
        };
        recorder.RecordingStopped += (sender, data) => RecordingStopped?.Invoke(this, data);
    }

    public WaveFormat WaveFormat
    {
        get => recorder.WaveFormat;
        set { }
    }

    public event EventHandler<WaveInEventArgs>? DataAvailable;
    public event EventHandler<StoppedEventArgs>? RecordingStopped;

    public void StartRecording() => recorder.StartRecording();
    public void StopRecording() => recorder.StopRecording();
    public void Dispose() => recorder.Dispose();
}

static class Hotkey
{
    private static readonly HashSet<string> WowProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Wow", "WowClassic", "WowClassicT", "WowT", "WowB", "Wow-64", "WowClassicB", "WowForever"
    };

    public static bool IsDown(Keys key) => (GetAsyncKeyState((int)key) & 0x8000) != 0;

    public static bool ModifiersMatch(bool ctrl, bool alt, bool shift) =>
        IsDown(Keys.ControlKey) == ctrl && IsDown(Keys.Menu) == alt && IsDown(Keys.ShiftKey) == shift;

    public static nint FocusedWowWindow(string? preferredProcess = null)
    {
        var window = GetForegroundWindow();
        return IsWowWindow(window, preferredProcess) ? window : 0;
    }

    private static bool IsGameProcess(string processName, string? preferredProcess) =>
        WowProcesses.Contains(processName)
        || (!string.IsNullOrWhiteSpace(preferredProcess)
            && string.Equals(processName, preferredProcess, StringComparison.OrdinalIgnoreCase));

    private static bool IsWowWindow(nint window, string? preferredProcess = null)
    {
        GetWindowThreadProcessId(window, out uint processId);
        if (processId == 0)
            return false;
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return IsGameProcess(process.ProcessName, preferredProcess);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    public static int? FindProcessIdByName(string name)
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint foreground);
        int? candidate = null;
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                if (process.Id == foreground || process.MainWindowHandle != 0)
                    candidate = process.Id;
                else
                    candidate ??= process.Id;
            }
        }
        return candidate;
    }

    public static int? FindWowProcessId()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint foreground);
        int? candidate = null;
        foreach (string name in WowProcesses)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    if (process.Id == foreground || process.MainWindowHandle != 0)
                        candidate = process.Id;
                    else
                        candidate ??= process.Id;
                }
            }
        }
        return candidate;
    }

    public static IEnumerable<string> ListCaptureProcessNames()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        int self = Environment.ProcessId;
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (process.Id == self)
                    continue;
                string name = process.ProcessName;
                if (process.MainWindowHandle != 0 || WowProcesses.Contains(name))
                    names.Add(name);
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException)
            {
            }
            finally
            {
                process.Dispose();
            }
        }
        return names
            .OrderBy(name => WowProcesses.Contains(name) ? 0 : 1)
            .ThenBy(name => name, StringComparer.OrdinalIgnoreCase);
    }

    public static async Task<(nint Window, string Message)> PressInWowAsync(
        Keys key, bool ctrl, bool alt, bool shift, int holdMs, nint expectedWindow = 0, CancellationToken cancellationToken = default, string? preferredProcess = null)
    {
        var window = GetForegroundWindow();
        if (expectedWindow != 0 && window != expectedWindow)
            return (0, "Recast skipped because focus changed.");
        if (!IsWowWindow(window, preferredProcess))
            return (0, "WoW isn't focused.");

        var keys = new List<Keys>();
        if (ctrl) keys.Add(Keys.LControlKey);
        if (alt) keys.Add(Keys.LMenu);
        if (shift) keys.Add(Keys.LShiftKey);
        keys.Add(key);
        var downs = keys.Select(value => MakeInput(value, false)).ToArray();
        if (window != GetForegroundWindow())
            return (0, "Focus changed.");
        uint sent = Send(downs);
        if (sent != downs.Length)
        {
            if (sent > 0)
                Send(keys.Take((int)sent).Reverse().Select(value => MakeInput(value, true)).ToArray());
            return (0, "Windows blocked the hotkey.");
        }

        try
        {
            await Task.Delay(Math.Clamp(holdMs, 40, 90), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            Send(keys.AsEnumerable().Reverse().Select(value => MakeInput(value, true)).ToArray());
            throw;
        }

        var ups = keys.AsEnumerable().Reverse().Select(value => MakeInput(value, true)).ToArray();
        if (Send(ups) != ups.Length)
            return (0, "Windows blocked the hotkey.");
        if (expectedWindow != 0 && GetForegroundWindow() != expectedWindow)
            return (0, "Focus changed.");
        if (!IsWowWindow(GetForegroundWindow(), preferredProcess))
            return (0, "WoW isn't focused.");
        return (window, $"Pressed {key}.");
    }

    private static uint Send(Input[] inputs) =>
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());

    private static Input MakeInput(Keys key, bool up)
    {
        uint scan = MapVirtualKey((uint)key, 4);
        uint flags = up ? 2u : 0u;
        if (scan != 0)
            flags |= 8u | ((scan & 0xff00) == 0xe000 ? 1u : 0u);
        return new Input
        {
            Type = 1,
            Data = new InputData
            {
                Keyboard = new KeyboardInput { VirtualKey = scan == 0 ? (ushort)key : (ushort)0, Scan = (ushort)(scan & 0xff), Flags = flags }
            }
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public InputData Data; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public MouseInput Mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput { public ushort VirtualKey, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);
}












