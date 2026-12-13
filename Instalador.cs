// Instalador de arquivo unico (por usuario, sem administrador). O mesmo exe vira o desinstalador.
//   /desinstalar   remove o programa
//   /silencioso    sem janela
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: AssemblyTitle("Instalador do QCY Widget")]
[assembly: AssemblyProduct("QCY Widget")]
[assembly: AssemblyVersion("1.1.0.0")]

namespace QcyWidget
{
    static class Installer
    {
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\QCY Widget";
        static readonly string Exe = Path.Combine(AppInfo.InstallDir, AppInfo.ExeName);
        static readonly string Uninstaller = Path.Combine(AppInfo.InstallDir, "Desinstalar.exe");
        static readonly string Shortcut = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppInfo.Name + ".lnk");

        public static bool IsInstalled { get { return File.Exists(Exe); } }

        public static void Install(bool startWithWindows)
        {
            CloseRunning();
            Directory.CreateDirectory(AppInfo.InstallDir);
            using (var from = Assembly.GetExecutingAssembly().GetManifestResourceStream(AppInfo.ExeName))
            using (var to = File.Create(Exe)) from.CopyTo(to);

            string self = Assembly.GetExecutingAssembly().Location;
            if (!string.Equals(self, Uninstaller, StringComparison.OrdinalIgnoreCase)) File.Copy(self, Uninstaller, true);

            CreateShortcut();
            Startup.Set(startWithWindows, Exe);
            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", AppInfo.Name);
                k.SetValue("DisplayVersion", AppInfo.Version);
                k.SetValue("DisplayIcon", Exe);
                k.SetValue("InstallLocation", AppInfo.InstallDir);
                k.SetValue("UninstallString", "\"" + Uninstaller + "\" /desinstalar");
                k.SetValue("QuietUninstallString", "\"" + Uninstaller + "\" /desinstalar /silencioso");
                k.SetValue("EstimatedSize", (int)((new FileInfo(Exe).Length + new FileInfo(Uninstaller).Length) / 1024));
                k.SetValue("NoModify", 1);
                k.SetValue("NoRepair", 1);
            }
        }

        public static void Uninstall()
        {
            CloseRunning();
            Startup.Set(false, null);
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
            File.Delete(Shortcut);
            File.Delete(Exe);
            if (File.Exists(AppInfo.SettingsFile)) File.Delete(AppInfo.SettingsFile);
            RemoveIfEmpty(Path.GetDirectoryName(AppInfo.SettingsFile));
        }

        /// <summary>Um exe nao consegue se apagar: deixa isso para o cmd, logo depois de sair. So apaga a pasta se estiver vazia.</summary>
        public static void RemoveSelfAfterExit()
        {
            string self = Assembly.GetExecutingAssembly().Location;
            if (!string.Equals(self, Uninstaller, StringComparison.OrdinalIgnoreCase)) { File.Delete(Uninstaller); RemoveIfEmpty(AppInfo.InstallDir); return; }
            Process.Start(new ProcessStartInfo("cmd.exe",
                "/c ping -n 3 127.0.0.1 >nul & del \"" + Uninstaller + "\" & rmdir \"" + AppInfo.InstallDir + "\"")
                { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
        }

        public static void Launch() { Process.Start(new ProcessStartInfo(Exe) { WorkingDirectory = AppInfo.InstallDir }); }

        static void CloseRunning()
        {
            if (AppInfo.QuitRunning(TimeSpan.FromSeconds(5))) return;
            int session = Process.GetCurrentProcess().SessionId;
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(AppInfo.ExeName)))
                using (p) if (p.SessionId == session) { p.Kill(); p.WaitForExit(3000); }
        }

        static void RemoveIfEmpty(string dir)
        {
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }

        static void CreateShortcut()
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(type);
            object link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { Shortcut });
            Action<string, string> set = (p, v) => link.GetType().InvokeMember(p, BindingFlags.SetProperty, null, link, new object[] { v });
            set("TargetPath", Exe);
            set("WorkingDirectory", AppInfo.InstallDir);
            set("Description", "Controle de ruído do fone QCY");
            link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        }
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            bool remove = args.Contains("/desinstalar");
            if (args.Contains("/silencioso"))
            {
                try
                {
                    if (remove) { Installer.Uninstall(); Installer.RemoveSelfAfterExit(); }
                    else Installer.Install(Startup.Enabled);
                    return 0;
                }
                catch (Exception) { return 1; }
            }
            new Application { ShutdownMode = ShutdownMode.OnMainWindowClose }.Run(new SetupWindow(remove).Window);
            return 0;
        }
    }

    sealed class SetupWindow
    {
        public readonly Window Window;
        readonly TextBlock heading, body;
        readonly Button action, close;
        readonly CheckBox auto;
        Action next;

        public SetupWindow(bool remove)
        {
            var assembly = Assembly.GetExecutingAssembly();
            using (var s = assembly.GetManifestResourceStream("Instalador.xaml")) Window = (Window)XamlReader.Load(s);
            Theme.Apply(Window.Resources);
            Backdrop.Attach(Window, false);

            heading = (TextBlock)Window.FindName("Heading");
            body = (TextBlock)Window.FindName("Body");
            action = (Button)Window.FindName("Action");
            close = (Button)Window.FindName("Close");
            auto = (CheckBox)Window.FindName("Auto");

            using (var s = assembly.GetManifestResourceStream("widget.ico"))
            {
                var frames = new IconBitmapDecoder(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
                ((Image)Window.FindName("Logo")).Source = frames.OrderByDescending(f => f.PixelWidth).First();
                Window.Icon = frames.First(f => f.PixelWidth == 32);
            }

            close.Click += (s, e) => Window.Close();
            action.Click += (s, e) => next();
            Window.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) Window.DragMove(); };
            Window.KeyDown += (s, e) => { if (e.Key == Key.Escape && close.IsEnabled) Window.Close(); };

            if (remove) AskRemove(); else AskInstall();
        }

        void Show(string title, string text, string button, Action onClick, bool showSwitch = false, bool danger = false)
        {
            heading.Text = title;
            body.Text = text;
            action.Content = button;
            AutomationProperties.SetName(action, button);
            action.SetResourceReference(Control.BackgroundProperty, danger ? "T.Danger" : "T.Accent");
            auto.Visibility = showSwitch ? Visibility.Visible : Visibility.Collapsed;
            next = onClick;
        }

        void AskInstall()
        {
            auto.IsChecked = Startup.Enabled;
            bool update = Installer.IsInstalled;
            Show("QCY Widget", "O controle de ruído do seu\nMeloBuds Pro, direto no PC.", update ? "Atualizar" : "Instalar", () =>
            {
                bool start = auto.IsChecked == true;
                Work(update ? "Atualizando…" : "Instalando…", () => Installer.Install(start), () =>
                    Show("Tudo pronto", "O widget fica na bandeja, perto do relógio.\nClique no ícone para mostrar ou esconder.", "Abrir QCY Widget",
                        () => { Installer.Launch(); Window.Close(); }));
            }, true);
        }

        void AskRemove()
        {
            Show("Remover o QCY Widget?", "As preferências também serão apagadas.\nNada muda no fone.", "Desinstalar", () =>
                Work("Removendo…", Installer.Uninstall, () =>
                {
                    Window.Closed += (s, e) => Installer.RemoveSelfAfterExit();
                    Show("Removido", "O QCY Widget saiu deste PC.", "Fechar", Window.Close);
                }), false, true);
        }

        async void Work(string label, Action job, Action done)
        {
            action.IsEnabled = close.IsEnabled = auto.IsEnabled = false;
            action.Content = label;
            string error = null;
            try { await Task.Run(job); }
            catch (Exception e) { error = e.Message; }
            action.IsEnabled = close.IsEnabled = auto.IsEnabled = true;
            if (error == null) done();
            else Show("Não deu certo", error, "Tentar de novo", () => Work(label, job, done));
        }
    }
}
