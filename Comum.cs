// Nomes e caminhos compartilhados entre o widget e o instalador.
using System;
using System.IO;
using System.Threading;
using Microsoft.Win32;

namespace QcyWidget
{
    static class AppInfo
    {
        public const string Name = "QCY Widget", Version = "1.1.0", ExeName = "QCY-Widget.exe";
        public const string MutexName = "Local\\QCY-Widget", ShowEvent = "Local\\QCY-Widget-Mostrar", QuitEvent = "Local\\QCY-Widget-Sair";

        static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        public static readonly string InstallDir = Path.Combine(Local, "Programs", "QCY Widget");
        public static readonly string SettingsFile = Path.Combine(Local, "QCY-Widget", "config.txt");

        /// <summary>Pede ao widget aberto que feche e espera ele sair. Devolve false se ele nao atendeu.</summary>
        public static bool QuitRunning(TimeSpan wait)
        {
            EventWaitHandle quit;
            if (EventWaitHandle.TryOpenExisting(QuitEvent, out quit)) using (quit) quit.Set();
            var limit = DateTime.UtcNow + wait;
            Mutex running;
            while (Mutex.TryOpenExisting(MutexName, out running))
            {
                running.Dispose();
                if (DateTime.UtcNow > limit) return false;
                Thread.Sleep(100);
            }
            return true;
        }
    }

    /// <summary>Entrada "iniciar com o Windows" do usuario atual.</summary>
    static class Startup
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool Enabled
        {
            get { using (var k = Registry.CurrentUser.OpenSubKey(Key)) return k != null && k.GetValue(AppInfo.Name) != null; }
        }

        public static void Set(bool enabled, string exe)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(Key))
                if (enabled) k.SetValue(AppInfo.Name, "\"" + exe + "\"");
                else k.DeleteValue(AppInfo.Name, false);
        }
    }
}
