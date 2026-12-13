// Widget flutuante (WPF) e icone na bandeja para o fone QCY: controle de ruido, bateria, musica e volume.
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.Win32;
using Windows.Devices.Bluetooth;
using Forms = System.Windows.Forms;

[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: AssemblyTitle("QCY Widget")]
[assembly: AssemblyProduct("QCY Widget")]
[assembly: AssemblyVersion("1.1.0.0")]

namespace QcyWidget
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool first;
            using (new Mutex(true, AppInfo.MutexName, out first))
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, AppInfo.ShowEvent))
            using (var quit = new EventWaitHandle(false, EventResetMode.AutoReset, AppInfo.QuitEvent))
            {
                if (!first) { show.Set(); return; } // ja esta aberto: so traz de volta

                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var widget = new Widget(app);
                ThreadPool.RegisterWaitForSingleObject(show, (s, t) => app.Dispatcher.BeginInvoke(new Action(widget.Show)), null, -1, false);
                ThreadPool.RegisterWaitForSingleObject(quit, (s, t) => app.Dispatcher.BeginInvoke(new Action(app.Shutdown)), null, -1, true);
                widget.Show();
                app.Run();
                widget.Close();
            }
        }
    }

    sealed class Widget
    {
        sealed class Scene
        {
            public string Label, FullName;
            public NoiseState State;
        }

        // Codigos do catalogo do MeloBuds Pro (modo, cena, nivel).
        static readonly Scene[] CancelScenes =
        {
            new Scene { Label = "Auto",    FullName = "Adaptativo: ajusta sozinho ao ambiente", State = new NoiseState(1, 5, 0) },
            new Scene { Label = "Interno", FullName = "Ambiente interno",                        State = new NoiseState(1, 1, 2) },
            new Scene { Label = "Trajeto", FullName = "Trajeto: ônibus, metrô, carro",           State = new NoiseState(1, 2, 2) },
            new Scene { Label = "Ruidoso", FullName = "Ambiente barulhento",                     State = new NoiseState(1, 3, 2) },
            new Scene { Label = "Vento",   FullName = "Contra o vento",                          State = new NoiseState(1, 4, 0) },
        };
        static readonly NoiseState[] TransparencyLevels =
        {
            new NoiseState(3, 2, 0), // o app oficial usa a cena 2 no nivel minimo
            new NoiseState(3, 1, 1), new NoiseState(3, 1, 2), new NoiseState(3, 1, 3),
            new NoiseState(3, 1, 4), new NoiseState(3, 1, 5), new NoiseState(3, 1, 6),
        };
        static readonly NoiseState NormalState = new NoiseState(NoiseState.Normal, 0, 0);

        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

        readonly Application app;
        readonly Window window;
        readonly Segmented modes, scenes;
        readonly FrameworkElement modesHost, captions, scenesHost, levelsHost, batteries;
        readonly Slider level, volume;
        readonly Button previous, toggle, next, mute;
        readonly UIElement playGlyph, pauseGlyph, waveNear, waveFar, muteGlyph;
        readonly TextBlock subtitle, message;
        readonly BatteryRow left, right;
        readonly ContextMenu menu;
        readonly Forms.NotifyIcon tray;
        readonly QcyClient client = new QcyClient();
        readonly VolumeControl volumeControl = new VolumeControl();
        readonly MediaControl mediaControl = new MediaControl();
        readonly Settings settings = Settings.Load();
        readonly DispatcherTimer levelTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        readonly DispatcherTimer refusedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };

        LinkStatus link = LinkStatus.Searching;
        NoiseState? actual, pending;
        Battery battery = new Battery { Left = -1, Right = -1, Case = -1 };
        bool refused, updatingLevel, updatingVolume, muted;
        DateTime volumeTouched;

        public Widget(Application app)
        {
            this.app = app;
            using (var s = Resource("Widget.xaml")) window = (Window)XamlReader.Load(s);
            app.Resources.MergedDictionaries.Add(window.Resources); // o menu vive fora da arvore da janela
            Theme.Apply(app.Resources);
            Backdrop.Attach(window, true);

            modesHost = Find<FrameworkElement>("Modes");
            captions = Find<FrameworkElement>("Captions");
            scenesHost = Find<FrameworkElement>("Scenes");
            levelsHost = Find<FrameworkElement>("Levels");
            batteries = Find<FrameworkElement>("Batteries");
            level = Find<Slider>("Level");
            subtitle = Find<TextBlock>("Subtitle");
            message = Find<TextBlock>("Message");
            volume = Find<Slider>("Volume");
            previous = Find<Button>("Previous");
            toggle = Find<Button>("Toggle");
            next = Find<Button>("Next");
            mute = Find<Button>("Mute");
            playGlyph = Find<UIElement>("PlayGlyph");
            pauseGlyph = Find<UIElement>("PauseGlyph");
            waveNear = Find<UIElement>("WaveNear");
            waveFar = Find<UIElement>("WaveFar");
            muteGlyph = Find<UIElement>("MuteGlyph");
            left = new BatteryRow(Find<Grid>("Batteries"), 0, "E", "esquerdo");
            right = new BatteryRow(Find<Grid>("Batteries"), 1, "D", "direito");

            modes = new Segmented(Find<Grid>("Modes"),
                new[] { Find<RadioButton>("Cancel"), Find<RadioButton>("Transparency"), Find<RadioButton>("Normal") }, 15, "T.Accent");
            modes.Chosen += i => Request(i == 0 ? settings.Cancel : i == 1 ? settings.Transparency : NormalState);

            scenes = new Segmented(Find<Grid>("Scenes"), CancelScenes.Select(c =>
            {
                var item = new RadioButton { Content = c.Label, ToolTip = c.FullName, Style = (Style)window.FindResource("TextSegment") };
                AutomationProperties.SetName(item, c.FullName);
                return item;
            }).ToArray(), 9, "T.Knob");
            scenes.Chosen += i => Request(CancelScenes[i].State);

            level.ValueChanged += (s, e) => { if (!updatingLevel) { levelTimer.Stop(); levelTimer.Start(); } };
            levelTimer.Tick += (s, e) => { levelTimer.Stop(); Request(TransparencyLevels[(int)level.Value]); };
            refusedTimer.Tick += (s, e) => SetRefused(false);

            previous.Click += (s, e) => mediaControl.Send(MediaCommand.Previous);
            toggle.Click += (s, e) => mediaControl.Send(MediaCommand.Toggle);
            next.Click += (s, e) => mediaControl.Send(MediaCommand.Next);
            mute.Click += (s, e) => volumeControl.Mute(!muted);
            volume.ValueChanged += (s, e) =>
            {
                if (updatingVolume) return;
                volumeTouched = DateTime.UtcNow;
                volumeControl.Set((int)Math.Round(volume.Value));
            };
            volume.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(GrabVolume), true);
            OnMedia(new MediaState());
            OnVolume(new VolumeState());

            menu = (ContextMenu)window.FindResource("Menu");
            BuildMenu();
            Find<Button>("Hide").Click += (s, e) => Hide();
            window.MouseRightButtonUp += (s, e) => OpenMenu(false);
            window.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ButtonState != MouseButtonState.Pressed) return;
                window.DragMove();
                settings.Left = window.Left;
                settings.Top = window.Top;
                settings.Save();
            };
            window.Closing += (s, e) => { if (window.IsVisible) { e.Cancel = true; Hide(); } }; // Alt+F4 apenas esconde

            client.CachedAddress = settings.Address;
            client.CachedAddressType = settings.AddressType;
            On<LinkStatus>(h => client.LinkChanged += h, OnLink);
            On<NoiseState>(h => client.NoiseChanged += h, OnNoise);
            On<Battery>(h => client.BatteryChanged += h, b => { battery = b; if (!OneSideOnly) SetRefused(false); else Render(); });
            On<bool>(h => client.SetFinished += h, ok => { pending = null; SetRefused(!ok); });
            On<VolumeState>(h => volumeControl.Changed += h, OnVolume);
            On<MediaState>(h => mediaControl.Changed += h, OnMedia);

            tray = new Forms.NotifyIcon { Text = AppInfo.Name, Visible = true };
            using (var s = Resource("widget.ico")) tray.Icon = new System.Drawing.Icon(s, Forms.SystemInformation.SmallIconSize);
            tray.MouseUp += (s, e) =>
            {
                if (e.Button == Forms.MouseButtons.Right) OpenMenu(true);
                else if (e.Button == Forms.MouseButtons.Left) Toggle();
            };

            SystemEvents.UserPreferenceChanged += (s, e) => window.Dispatcher.BeginInvoke(new Action(() =>
            {
                Theme.Apply(app.Resources);
                Backdrop.Refresh(window);
            }));
            Render();
        }

        T Find<T>(string name) where T : class { return (T)window.FindName(name); }

        static Stream Resource(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }

        /// <summary>Liga um evento do cliente (thread de fundo) a um tratador na thread da interface.</summary>
        void On<T>(Action<Action<T>> subscribe, Action<T> handler)
        {
            subscribe(v => window.Dispatcher.BeginInvoke(handler, v));
        }

        // ---------- janela e menu ----------

        void BuildMenu()
        {
            var toggle = new MenuItem();
            toggle.Click += (s, e) => Toggle();
            var startup = new MenuItem { Header = "Iniciar com o Windows" };
            startup.Click += (s, e) => Startup.Set(!Startup.Enabled, Assembly.GetExecutingAssembly().Location);
            var quit = new MenuItem { Header = "Sair e liberar o fone" };
            quit.Click += (s, e) => app.Shutdown();
            menu.Items.Add(toggle);
            menu.Items.Add(startup);
            menu.Items.Add(new Separator());
            menu.Items.Add(quit);
            menu.Placement = PlacementMode.MousePoint;
            menu.Opened += (s, e) =>
            {
                toggle.Header = window.IsVisible ? "Esconder widget" : "Mostrar widget";
                startup.IsChecked = Startup.Enabled;
            };
        }

        void OpenMenu(bool fromTray)
        {
            menu.IsOpen = true;
            // Pela bandeja o programa nao tem o foco, e sem ele o menu nao fecharia ao clicar fora.
            // Pela janela ja tem; pedir de novo a desativaria e fecharia o menu na hora.
            var source = fromTray ? PresentationSource.FromVisual(menu) as HwndSource : null;
            if (source != null) SetForegroundWindow(source.Handle);
        }

        void Toggle() { if (window.IsVisible) Hide(); else Show(); }

        public void Show()
        {
            if (!window.IsVisible)
            {
                Place();
                window.Show();
            }
            client.Background = false;
            client.Start();
            volumeControl.Active = mediaControl.Active = true;
        }

        // Escondido, continua ligado ao fone para reabrir na hora. O fone aceita uma conexao de controle por vez:
        // para usar o app do celular e preciso sair do widget.
        void Hide()
        {
            window.Hide();
            volumeControl.Active = mediaControl.Active = false;
            client.Background = true;
            Remember();
        }

        public void Close()
        {
            tray.Dispose();
            Remember();
            client.Stop().Wait(3000);
        }

        void Remember()
        {
            settings.Address = client.CachedAddress;
            settings.AddressType = client.CachedAddressType;
            settings.Save();
        }

        void Place()
        {
            var area = SystemParameters.WorkArea;
            double x = double.IsNaN(settings.Left) ? area.Right - window.Width - 16 : settings.Left;
            double y = double.IsNaN(settings.Top) ? area.Bottom - window.Height - 16 : settings.Top;
            // Uma versao nova pode ser mais alta: cresce para cima em vez de ir para tras da barra de tarefas.
            if (settings.Height != window.Height)
            {
                if (y + window.Height > area.Bottom) y += settings.Height - window.Height;
                if (!double.IsNaN(settings.Top)) settings.Top = y;
                settings.Height = window.Height;
            }
            // Um monitor pode ter sido desligado desde a ultima vez: garante que a janela fique alcancavel.
            double minX = SystemParameters.VirtualScreenLeft, minY = SystemParameters.VirtualScreenTop;
            window.Left = Math.Max(minX, Math.Min(minX + SystemParameters.VirtualScreenWidth - window.Width, x));
            window.Top = Math.Max(minY, Math.Min(minY + SystemParameters.VirtualScreenHeight - window.Height, y));
        }

        // ---------- musica e volume ----------

        void OnMedia(MediaState s)
        {
            previous.IsEnabled = s.CanPrevious;
            toggle.IsEnabled = s.CanToggle;
            next.IsEnabled = s.CanNext;
            playGlyph.Visibility = s.Playing ? Visibility.Hidden : Visibility.Visible;
            pauseGlyph.Visibility = s.Playing ? Visibility.Visible : Visibility.Hidden;
            Name(toggle, s.Playing ? "Pausar" : "Tocar");
        }

        void OnVolume(VolumeState s)
        {
            volume.IsEnabled = mute.IsEnabled = s.Output != null;
            volume.Opacity = s.Output != null ? 1 : 0.35;
            volume.ToolTip = s.Output == null ? "Nenhuma saída de áudio" : s.Output + ": " + s.Percent + "%";
            muted = s.Muted;
            Name(mute, muted ? "Ativar som" : "Silenciar");

            // Com a mao no controle, leituras de um instante atras o fariam pular para tras.
            if (!volume.IsMouseCaptureWithin && DateTime.UtcNow - volumeTouched > TimeSpan.FromMilliseconds(500))
            {
                updatingVolume = true;
                volume.Value = s.Percent;
                updatingVolume = false;
            }
            bool silent = muted || s.Percent == 0;
            muteGlyph.Visibility = silent ? Visibility.Visible : Visibility.Hidden;
            waveNear.Visibility = silent ? Visibility.Hidden : Visibility.Visible;
            waveFar.Visibility = silent || s.Percent < 50 ? Visibility.Hidden : Visibility.Visible;
        }

        static void Name(Button b, string text)
        {
            b.ToolTip = text;
            AutomationProperties.SetName(b, text);
        }

        /// <summary>O Slider leva o botao ate o clique mas nao o segura. Entrega o clique a ele, para poder arrastar direto.</summary>
        void GrabVolume(object sender, MouseButtonEventArgs e)
        {
            if (!e.Handled) return; // o clique ja foi no proprio botao
            volume.UpdateLayout();
            ((Track)volume.Template.FindName("PART_Track", volume)).Thumb.RaiseEvent(
                new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
        }

        // ---------- estado ----------

        void Request(NoiseState s)
        {
            if (link != LinkStatus.Connected) return;
            pending = s;
            client.SetNoise(s);
            SetRefused(false);
        }

        void OnLink(LinkStatus s)
        {
            link = s;
            if (s != LinkStatus.Connected)
            {
                actual = pending = null;
                levelTimer.Stop();
            }
            SetRefused(false);
        }

        void OnNoise(NoiseState s)
        {
            if (link != LinkStatus.Connected) return;
            actual = s;
            // Guarda a ultima escolha de cada modo, ignorando valores de passagem durante uma troca.
            if (pending == null || pending.Value.Equals(s))
            {
                if (s.Mode == NoiseState.Cancel) settings.Cancel = s;
                if (s.Mode == NoiseState.Transparency) settings.Transparency = s;
            }
            Render();
        }

        void SetRefused(bool value)
        {
            refused = value;
            refusedTimer.Stop();
            if (value) refusedTimer.Start();
            Render();
        }

        bool OneSideOnly { get { return (battery.Left < 0) != (battery.Right < 0); } }

        void Render()
        {
            bool connected = link == LinkStatus.Connected;
            var shown = connected ? pending ?? actual : null;
            byte mode = shown == null ? (byte)0 : shown.Value.Mode;
            bool changingMode = pending != null && !(actual != null && actual.Value.Mode == mode);

            modesHost.IsEnabled = connected;
            modesHost.Opacity = captions.Opacity = connected ? 1 : 0.45;
            modes.Show(mode == NoiseState.Cancel ? 0 : mode == NoiseState.Transparency ? 1 : mode == NoiseState.Normal ? 2 : -1, changingMode);

            if (mode == NoiseState.Cancel)
                scenes.Show(Array.FindIndex(CancelScenes, c => c.State.Scene == shown.Value.Scene), pending != null && !changingMode);
            if (mode == NoiseState.Transparency && !levelTimer.IsEnabled)
            {
                updatingLevel = true;
                level.Value = shown.Value.Level;
                updatingLevel = false;
            }

            Motion.Fade(batteries, connected);
            left.Show(battery.Left);
            right.Show(battery.Right);

            subtitle.Text = link == LinkStatus.BluetoothOff ? "Bluetooth desligado"
                          : link == LinkStatus.Searching ? "Procurando…"
                          : link == LinkStatus.Connecting ? "Conectando…"
                          : pending != null ? "Aplicando…" : "Conectado";

            string text = Message(mode);
            if (text != null) message.Text = text;
            Motion.Fade(message, text != null);
            Motion.Fade(scenesHost, text == null && mode == NoiseState.Cancel);
            Motion.Fade(levelsHost, text == null && mode == NoiseState.Transparency);
        }

        /// <summary>Texto da area de detalhe, ou null quando ela mostra os ajustes do modo.</summary>
        string Message(byte mode)
        {
            if (link == LinkStatus.BluetoothOff) return "Ligue o Bluetooth do PC para continuar.";
            if (link == LinkStatus.Searching) return "Tire o fone do estojo e feche o app da QCY no celular.";
            if (link == LinkStatus.Connecting) return "Costuma levar uns 10 segundos.";
            bool off = mode == NoiseState.Normal && pending == null;
            if (OneSideOnly && (refused || off))
                return "Ligue também o lado " + (battery.Left < 0 ? "esquerdo" : "direito") + " para trocar de modo.";
            if (refused) return "O fone não aceitou a troca. Coloque os dois lados no ouvido e tente de novo.";
            if (mode == NoiseState.Normal) return "Controle de ruído desligado.";
            return mode == 0 ? "" : null;
        }
    }

    /// <summary>Uma linha do indicador de bateria: lado, porcentagem e pilha desenhada.</summary>
    sealed class BatteryRow
    {
        const double FillWidth = 16;
        readonly TextBlock percent = new TextBlock { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        readonly Border fill = new Border { CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left };
        readonly string name;

        public BatteryRow(Grid host, int row, string label, string name)
        {
            this.name = name;
            var side = new TextBlock { Text = label, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            side.SetResourceReference(TextBlock.ForegroundProperty, "T.Secondary");

            var shell = new Border { Width = FillWidth + 5, Height = 10, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1), Padding = new Thickness(1.5), Child = fill };
            shell.SetResourceReference(Border.BorderBrushProperty, "T.Secondary");
            var tip = new Border { Width = 1.5, Height = 4, CornerRadius = new CornerRadius(0, 1, 1, 0), Margin = new Thickness(1, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            tip.SetResourceReference(Border.BackgroundProperty, "T.Secondary");
            var cell = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            cell.Children.Add(shell);
            cell.Children.Add(tip);

            UIElement[] cells = { side, percent, cell };
            for (int c = 0; c < cells.Length; c++)
            {
                Grid.SetRow(cells[c], row);
                Grid.SetColumn(cells[c], c);
                host.Children.Add(cells[c]);
            }
        }

        public void Show(int value)
        {
            percent.Text = value < 0 ? "–" : value + "%";
            AutomationProperties.SetName(percent, "Bateria do lado " + name + ": " + (value < 0 ? "desligado" : value + "%"));
            fill.Width = value < 0 ? 0 : Math.Max(2, FillWidth * value / 100);
            fill.SetResourceReference(Border.BackgroundProperty, value <= 20 ? "T.Danger" : value <= 40 ? "T.Warning" : "T.Success");
            // No fim da carga a pilha e so um risco: o numero tambem avisa.
            percent.SetResourceReference(TextBlock.ForegroundProperty, value >= 0 && value <= 20 ? "T.Danger" : "T.Text");
        }
    }

    /// <summary>Preferencias em %LOCALAPPDATA%\QCY-Widget\config.txt (chave=valor).</summary>
    sealed class Settings
    {
        public double Left = double.NaN, Top = double.NaN;
        public double Height = 214; // da janela quando a posicao foi salva; a versao 1.0 nao gravava
        public ulong Address;
        public BluetoothAddressType AddressType = BluetoothAddressType.Random;
        public NoiseState Cancel = new NoiseState(NoiseState.Cancel, 1, 2);             // padrao do catalogo
        public NoiseState Transparency = new NoiseState(NoiseState.Transparency, 1, 4); // padrao do catalogo

        public static Settings Load()
        {
            var r = new Settings();
            try
            {
                if (!File.Exists(AppInfo.SettingsFile)) return r;
                foreach (var line in File.ReadAllLines(AppInfo.SettingsFile))
                {
                    int i = line.IndexOf('=');
                    if (i < 0) continue;
                    string k = line.Substring(0, i), v = line.Substring(i + 1);
                    if (k == "esquerda") r.Left = double.Parse(v, CultureInfo.InvariantCulture);
                    else if (k == "topo") r.Top = double.Parse(v, CultureInfo.InvariantCulture);
                    else if (k == "altura") r.Height = double.Parse(v, CultureInfo.InvariantCulture);
                    else if (k == "endereco") r.Address = Convert.ToUInt64(v, 16);
                    else if (k == "tipo") r.AddressType = (BluetoothAddressType)int.Parse(v);
                    else if (k == "cancelamento") r.Cancel = ParseState(v, NoiseState.Cancel, r.Cancel);
                    else if (k == "transparencia") r.Transparency = ParseState(v, NoiseState.Transparency, r.Transparency);
                }
            }
            catch (Exception) { return new Settings(); } // arquivo corrompido: volta ao padrao
            return r;
        }

        static NoiseState ParseState(string v, byte mode, NoiseState fallback)
        {
            var p = v.Split(' ');
            if (p.Length != 3 || Convert.ToByte(p[0], 16) != mode) return fallback;
            return new NoiseState(mode, Convert.ToByte(p[1], 16), Convert.ToByte(p[2], 16));
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(AppInfo.SettingsFile));
                File.WriteAllLines(AppInfo.SettingsFile, new[]
                {
                    "esquerda=" + Left.ToString(CultureInfo.InvariantCulture),
                    "topo=" + Top.ToString(CultureInfo.InvariantCulture),
                    "altura=" + Height.ToString(CultureInfo.InvariantCulture),
                    "endereco=" + Address.ToString("X12"),
                    "tipo=" + (int)AddressType,
                    "cancelamento=" + Cancel,
                    "transparencia=" + Transparency,
                });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
