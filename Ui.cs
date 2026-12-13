// Base visual compartilhada entre o widget e o instalador: tema, material translucido e controles.
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Microsoft.Win32;

namespace QcyWidget
{
    static class Theme
    {
        public static bool IsLight
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return k == null || !Equals(k.GetValue("AppsUseLightTheme"), 0);
            }
        }

        /// <summary>Preenche as cores T.* usadas como DynamicResource no XAML.</summary>
        public static void Apply(ResourceDictionary r)
        {
            bool light = IsLight;
            Set(r, "T.Text", light ? "#1D1D1F" : "#F5F5F7");
            Set(r, "T.Secondary", light ? "#D93C3C43" : "#B8EBEBF5");
            Set(r, "T.Accent", light ? "#007AFF" : "#0A84FF");
            Set(r, "T.Success", light ? "#28B24C" : "#30D158");
            Set(r, "T.Warning", light ? "#F58600" : "#FF9F0A");
            Set(r, "T.Danger", light ? "#E0302A" : "#FF453A");
            Set(r, "T.Track", light ? "#17000000" : "#24FFFFFF");
            Set(r, "T.TrackHover", light ? "#26000000" : "#3DFFFFFF");
            Set(r, "T.Knob", light ? "#FFFFFFFF" : "#52FFFFFF");
            Set(r, "T.Menu", light ? "#FFFBFBFD" : "#FF2C2C2E");
        }

        static void Set(ResourceDictionary r, string key, string color)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            b.Freeze();
            r[key] = b;
        }
    }

    /// <summary>Material acrilico, cantos arredondados e sombra do proprio Windows 11.</summary>
    static class Backdrop
    {
        const int DarkMode = 20, CornerPreference = 33;
        const int AccentPolicyAttribute = 19, AcrylicBlurBehind = 4;
        const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80;

        [StructLayout(LayoutKind.Sequential)]
        struct Margins { public int Left, Right, Top, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct AccentPolicy { public int State, Flags; public uint Tint; public int Animation; }

        [StructLayout(LayoutKind.Sequential)]
        struct CompositionData { public int Attribute; public IntPtr Data; public int Size; }

        // O acrilico oficial (DWMWA_SYSTEMBACKDROP_TYPE) vira cor chapada sem foco, que e o estado normal de um widget.
        [DllImport("user32.dll")] static extern int SetWindowCompositionAttribute(IntPtr h, ref CompositionData d);

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref Margins m);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);

        public static void Attach(Window w, bool floating)
        {
            w.SourceInitialized += (s, e) =>
            {
                var source = (HwndSource)PresentationSource.FromVisual(w);
                source.CompositionTarget.BackgroundColor = Colors.Transparent;
                var m = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                DwmExtendFrameIntoClientArea(source.Handle, ref m);
                Attribute(source.Handle, CornerPreference, 2);
                Refresh(w);
                if (!floating) return;
                // Fora do Alt+Tab.
                SetWindowLong(source.Handle, GWL_EXSTYLE, GetWindowLong(source.Handle, GWL_EXSTYLE) | WS_EX_TOOLWINDOW);
            };
        }

        public static void Refresh(Window w)
        {
            var h = new WindowInteropHelper(w).Handle;
            if (h == IntPtr.Zero) return;
            Attribute(h, DarkMode, Theme.IsLight ? 0 : 1);
            var policy = new AccentPolicy { State = AcrylicBlurBehind, Flags = 2, Tint = Theme.IsLight ? 0xC4F6F3F3 : 0xB8201C1C }; // AABBGGRR
            var size = Marshal.SizeOf(policy);
            var memory = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(policy, memory, false);
                var data = new CompositionData { Attribute = AccentPolicyAttribute, Data = memory, Size = size };
                SetWindowCompositionAttribute(h, ref data);
            }
            finally { Marshal.FreeHGlobal(memory); }
        }

        static void Attribute(IntPtr h, int attr, int value) { DwmSetWindowAttribute(h, attr, ref value, 4); }
    }

    static class Motion
    {
        static bool Enabled { get { return SystemParameters.ClientAreaAnimation; } }

        public static void To(IAnimatable target, DependencyProperty p, double value, int ms, IEasingFunction ease = null)
        {
            target.BeginAnimation(p, new DoubleAnimation(value, TimeSpan.FromMilliseconds(Enabled ? ms : 0))
            {
                EasingFunction = ease ?? new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }

        /// <summary>Mostra ou esconde com dissolucao, mantendo o lugar no layout.</summary>
        public static void Fade(FrameworkElement e, bool visible)
        {
            if ((e.Visibility == Visibility.Visible) == visible) return;
            if (!visible) { e.Visibility = Visibility.Hidden; return; }
            e.Visibility = Visibility.Visible;
            e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Enabled ? 220 : 0)));
        }

        public static void Breathe(UIElement e)
        {
            if (!Enabled) return;
            e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0.55, TimeSpan.FromMilliseconds(650))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            });
        }
    }

    /// <summary>Controle segmentado: trilho, marcador deslizante e um RadioButton por opcao.</summary>
    sealed class Segmented
    {
        const double Gap = 3;

        readonly Grid host;
        readonly RadioButton[] items;
        readonly Border knob;
        readonly TranslateTransform offset = new TranslateTransform();
        int index = -1;
        bool updating, busy;

        /// <summary>A pessoa escolheu a opcao de indice dado.</summary>
        public event Action<int> Chosen;

        public Segmented(Grid host, RadioButton[] items, double radius, string knobBrush)
        {
            this.host = host;
            this.items = items;
            host.Children.Clear();

            var track = new Border { CornerRadius = new CornerRadius(radius) };
            track.SetResourceReference(Border.BackgroundProperty, "T.Track");
            knob = new Border
            {
                CornerRadius = new CornerRadius(radius - Gap),
                Margin = new Thickness(Gap),
                HorizontalAlignment = HorizontalAlignment.Left,
                RenderTransform = offset,
                Opacity = 0,
                Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Direction = 270, Opacity = 0.18 }
            };
            knob.SetResourceReference(Border.BackgroundProperty, knobBrush);
            var grid = new UniformGrid { Rows = 1 };
            for (int i = 0; i < items.Length; i++)
            {
                int n = i;
                items[i].Checked += (s, e) => { if (!updating && Chosen != null) Chosen(n); };
                grid.Children.Add(items[i]);
            }
            host.Children.Add(track);
            host.Children.Add(knob);
            host.Children.Add(grid);
            host.SizeChanged += (s, e) =>
            {
                knob.Width = Math.Max(0, host.ActualWidth / items.Length - 2 * Gap);
                offset.BeginAnimation(TranslateTransform.XProperty, null);
                offset.X = Target;
            };
        }

        double Target { get { return Math.Max(0, index) * host.ActualWidth / items.Length; } }

        /// <summary>Reflete um estado sem disparar Chosen. waiting = ainda nao confirmado pelo fone.</summary>
        public void Show(int i, bool waiting)
        {
            updating = true;
            for (int n = 0; n < items.Length; n++) items[n].IsChecked = n == i;
            updating = false;

            bool appearing = index < 0 && i >= 0, moved = i != index;
            index = i;
            if (moved && i >= 0)
                Motion.To(offset, TranslateTransform.XProperty, Target, appearing ? 0 : 380, new BackEase { Amplitude = 0.22, EasingMode = EasingMode.EaseOut });
            if (moved || waiting != busy)
            {
                busy = waiting;
                if (waiting && i >= 0) Motion.Breathe(knob);
                else Motion.To(knob, UIElement.OpacityProperty, i >= 0 ? 1 : 0, 200);
            }
        }
    }
}
