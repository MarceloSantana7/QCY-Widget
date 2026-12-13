// Volume e reproducao de musica pelo proprio Windows. Nada aqui fala com o fone: vale para a saida de
// audio padrao e para o app que estiver tocando, como as teclas de midia do teclado.
using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Control;

namespace QcyWidget
{
    /// <summary>Saida de audio padrao. Output e null quando nao ha nenhuma.</summary>
    struct VolumeState
    {
        public string Output;
        public int Percent;
        public bool Muted;
    }

    /// <summary>O que o app que esta tocando aceita agora.</summary>
    struct MediaState
    {
        public bool CanPrevious, CanToggle, CanNext, Playing;
    }

    enum MediaCommand { Previous, Toggle, Next }

    /// <summary>
    /// Le o estado de tempos em tempos enquanto ativo e o publica a cada leitura, em thread de fundo.
    /// Publicar sempre, e nao so nas mudancas, deixa a interface se corrigir sozinha.
    /// </summary>
    abstract class Poller
    {
        static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(400);
        readonly SemaphoreSlim wake = new SemaphoreSlim(0);
        volatile bool active;

        protected Poller() { Task.Run((Func<Task>)RunAsync); }

        public bool Active { set { active = value; Wake(); } }

        protected void Wake() { wake.Release(); }

        protected abstract Task StepAsync();

        async Task RunAsync()
        {
            for (;;)
            {
                await wake.WaitAsync(active ? Interval : Timeout.InfiniteTimeSpan);
                while (wake.Wait(0)) { }
                if (active) await StepAsync();
            }
        }
    }

    sealed class VolumeControl : Poller
    {
        public event Action<VolumeState> Changed;

        readonly object sync = new object();
        int? wantedPercent;
        bool? wantedMute;

        IMMDeviceEnumerator devices;
        IAudioEndpointVolume volume;
        string id, name;

        /// <summary>Ajusta o volume (0 a 100) e tira do mudo. Pedidos seguidos se sobrepoem: so o ultimo vale.</summary>
        public void Set(int percent)
        {
            lock (sync) { wantedPercent = percent; wantedMute = false; }
            Wake();
        }

        public void Mute(bool on)
        {
            lock (sync) wantedMute = on;
            Wake();
        }

        protected override Task StepAsync()
        {
            int? percent;
            bool? mute;
            lock (sync) { percent = wantedPercent; mute = wantedMute; wantedPercent = null; wantedMute = null; }

            var now = new VolumeState();
            try
            {
                if (Open())
                {
                    var context = Guid.Empty;
                    if (percent != null) volume.SetMasterVolumeLevelScalar(percent.Value / 100f, ref context);
                    if (mute != null) volume.SetMute(mute.Value, ref context);
                    now.Percent = (int)Math.Round(volume.GetMasterVolumeLevelScalar() * 100);
                    now.Muted = volume.GetMute();
                    now.Output = name;
                }
            }
            catch (Exception) { id = null; } // a saida sumiu no meio da chamada: abre de novo na proxima leitura

            if (Changed != null) Changed(now);
            return Task.FromResult(0);
        }

        /// <summary>Acompanha a saida padrao, que muda quando o fone conecta ou a pessoa troca nas configuracoes.</summary>
        bool Open()
        {
            if (devices == null) devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            IMMDevice device;
            if (devices.GetDefaultAudioEndpoint(0, 1, out device) != 0) { id = null; return false; } // saida, multimidia
            try
            {
                string current = device.GetId();
                if (current == id) return true;
                var iid = typeof(IAudioEndpointVolume).GUID;
                volume = (IAudioEndpointVolume)device.Activate(ref iid, 23, IntPtr.Zero); // CLSCTX_ALL
                name = FriendlyName(device);
                id = current;
                return true;
            }
            finally { Marshal.ReleaseComObject(device); }
        }

        static string FriendlyName(IMMDevice device)
        {
            var key = new PropertyKey { Id = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Index = 14 };
            PropVariant v;
            device.OpenPropertyStore(0).GetValue(ref key, out v);
            try { return v.Type == 31 ? Marshal.PtrToStringUni(v.Pointer) : ""; } // VT_LPWSTR
            finally { PropVariantClear(ref v); }
        }

        // ---------- Core Audio (a ordem dos metodos e a da tabela COM: nao reordenar) ----------

        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant v);

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            void EnumAudioEndpoints();
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [return: MarshalAs(UnmanagedType.IUnknown)] object Activate(ref Guid iid, int context, IntPtr parameters);
            IPropertyStore OpenPropertyStore(int access);
            [return: MarshalAs(UnmanagedType.LPWStr)] string GetId();
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            void GetCount();
            void GetAt();
            void GetValue(ref PropertyKey key, out PropVariant value);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PropertyKey { public Guid Id; public int Index; }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        struct PropVariant { [FieldOffset(0)] public short Type; [FieldOffset(8)] public IntPtr Pointer; }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            void RegisterControlChangeNotify();
            void UnregisterControlChangeNotify();
            void GetChannelCount();
            void SetMasterVolumeLevel();
            void SetMasterVolumeLevelScalar(float level, ref Guid context);
            void GetMasterVolumeLevel();
            float GetMasterVolumeLevelScalar();
            void SetChannelVolumeLevel();
            void SetChannelVolumeLevelScalar();
            void GetChannelVolumeLevel();
            void GetChannelVolumeLevelScalar();
            void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
            [return: MarshalAs(UnmanagedType.Bool)] bool GetMute();
        }
    }

    sealed class MediaControl : Poller
    {
        public event Action<MediaState> Changed;

        readonly ConcurrentQueue<MediaCommand> commands = new ConcurrentQueue<MediaCommand>();
        GlobalSystemMediaTransportControlsSessionManager manager;

        public void Send(MediaCommand c)
        {
            commands.Enqueue(c);
            Wake();
        }

        protected override async Task StepAsync()
        {
            var now = new MediaState();
            try
            {
                if (manager == null) manager = await Rt.Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
                var session = manager.GetCurrentSession();
                MediaCommand c;
                while (commands.TryDequeue(out c))
                {
                    if (session == null) continue;
                    var sent = Rt.Wait(c == MediaCommand.Previous ? session.TrySkipPreviousAsync()
                                     : c == MediaCommand.Next ? session.TrySkipNextAsync()
                                     : session.TryTogglePlayPauseAsync());
                    await Task.WhenAny(sent, Task.Delay(2000)); // um app travado nao pode prender os botoes
                }
                if (session != null)
                {
                    var info = session.GetPlaybackInfo();
                    now.CanPrevious = info.Controls.IsPreviousEnabled;
                    now.CanToggle = info.Controls.IsPlayPauseToggleEnabled;
                    now.CanNext = info.Controls.IsNextEnabled;
                    now.Playing = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                }
            }
            catch (Exception) { manager = null; now = new MediaState(); } // o app fechou no meio: recomeca na proxima leitura

            if (Changed != null) Changed(now);
        }
    }
}
