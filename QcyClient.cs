// Comunicacao com fones QCY via Bluetooth LE (servico GATT A001).
// Compila com o csc.exe do .NET Framework (C# 5), por isso a sintaxe conservadora.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace QcyWidget
{
    /// <summary>Os 3 bytes do comando 0x17: modo, cena e nivel.</summary>
    struct NoiseState : IEquatable<NoiseState>
    {
        public const byte Cancel = 1, Normal = 2, Transparency = 3;

        public readonly byte Mode, Scene, Level;

        public NoiseState(byte mode, byte scene, byte level) { Mode = mode; Scene = scene; Level = level; }

        public bool Equals(NoiseState o) { return Mode == o.Mode && Scene == o.Scene && Level == o.Level; }
        public override bool Equals(object o) { return o is NoiseState && Equals((NoiseState)o); }
        public override int GetHashCode() { return (Mode << 16) | (Scene << 8) | Level; }
        public override string ToString() { return string.Format("{0:X2} {1:X2} {2:X2}", Mode, Scene, Level); }
    }

    /// <summary>Bateria em %, ou -1 quando o fone nao informa (lado desligado ou na caixa).</summary>
    struct Battery
    {
        public int Left, Right, Case;
    }

    enum LinkStatus { Searching, Connecting, Connected, BluetoothOff }

    static class QcyProtocol
    {
        public const byte OpNoise = 0x17;
        public const byte OpQuery = 0xFE;

        // FF <tamanho do corpo> <opcode> <qtd parametros> <parametros...>
        // So existem construtores para consulta e modo de ruido. Os opcodes 01, 02 e 03
        // (reset, apagar pareamento, reset de fabrica) nunca sao emitidos por este programa.
        public static byte[] QueryNoise() { return new byte[] { 0xFF, 0x03, OpQuery, 0x01, OpNoise }; }

        public static byte[] SetNoise(NoiseState s)
        {
            return new byte[] { 0xFF, 0x05, OpNoise, 0x03, s.Mode, s.Scene, s.Level };
        }

        /// <summary>
        /// Aceita apenas o quadro com um unico bloco 0x17. O pacote geral do fone nao serve:
        /// nele o bloco 2C declara 3 bytes mas traz 4, o que desalinha qualquer leitura sequencial.
        /// </summary>
        public static NoiseState? ParseNoise(byte[] d)
        {
            if (d.Length != 7 || d[0] != 0xFF || d[1] != 0x05 || d[2] != OpNoise || d[3] != 0x03) return null;
            if (d[4] < NoiseState.Cancel || d[4] > NoiseState.Transparency) return null;
            return new NoiseState(d[4], d[5], d[6]);
        }

        public static Battery? ParseBattery(byte[] d)
        {
            if (d.Length < 3) return null;
            return new Battery { Left = Percent(d[0]), Right = Percent(d[1]), Case = Percent(d[2]) };
        }

        // O bit 7 indica "carregando"; 0 significa sem leitura.
        static int Percent(byte b)
        {
            int v = b & 0x7F;
            return v == 0 || v > 100 ? -1 : v;
        }

        /// <summary>Enderecos classicos (controle e outro lado) embutidos no anuncio BLE da QCY.</summary>
        public static ulong[] AdvertisedAddresses(byte[] d)
        {
            var r = new List<ulong>();
            if (d.Length >= 17) r.Add(Join(d, 12, 11, 13, 16, 15, 14));
            if (d.Length >= 24) r.Add(Join(d, 19, 18, 20, 23, 22, 21));
            return r.ToArray();
        }

        static ulong Join(byte[] d, params int[] order)
        {
            ulong a = 0;
            foreach (int i in order) a = (a << 8) | d[i];
            return a;
        }
    }

    /// <summary>Mantem a ligacao com o fone, reconectando sozinho. Os eventos saem em threads de fundo.</summary>
    sealed class QcyClient
    {
        const ushort QcyCompanyId = 0x521C;
        static readonly TimeSpan ScanTime = TimeSpan.FromSeconds(12);
        static readonly TimeSpan ConnectTime = TimeSpan.FromSeconds(30);
        static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);
        static readonly TimeSpan BackgroundRetryDelay = TimeSpan.FromSeconds(30);
        static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(15);

        public event Action<LinkStatus> LinkChanged;
        public event Action<NoiseState> NoiseChanged;
        public event Action<Battery> BatteryChanged;
        /// <summary>Fim de um pedido de troca: true se o fone confirmou o modo pedido.</summary>
        public event Action<bool> SetFinished;
        public event Action<string> Log;

        /// <summary>Ultimo endereco BLE que funcionou (reserva para quando o fone nao esta anunciando).</summary>
        public ulong CachedAddress;
        public BluetoothAddressType CachedAddressType = BluetoothAddressType.Random;

        readonly object sync = new object();
        readonly SemaphoreSlim wake = new SemaphoreSlim(0);
        readonly SemaphoreSlim retryNow = new SemaphoreSlim(0);
        volatile bool background;
        NoiseState? wanted;
        CancellationTokenSource stop;
        Task loop = Task.FromResult(0);

        public void Start()
        {
            if (stop != null) return;
            stop = new CancellationTokenSource();
            var ct = stop.Token;
            var previous = loop;
            loop = Task.Run(async () => { await previous; await RunAsync(ct); });
        }

        /// <summary>Solta o fone (deixa o app do celular conectar). Pode chamar Start de novo depois.</summary>
        public Task Stop()
        {
            if (stop != null) { stop.Cancel(); stop = null; }
            return loop;
        }

        /// <summary>
        /// Em segundo plano (widget escondido) a ligacao continua, mas, sem o fone por perto, as buscas ficam
        /// espacadas para nao ocupar o radio o tempo todo. Ao voltar, procura na hora.
        /// </summary>
        public bool Background
        {
            set { background = value; if (!value) retryNow.Release(); }
        }

        /// <summary>Pede um modo. Cliques rapidos se sobrepoem: so o ultimo vale.</summary>
        public void SetNoise(NoiseState s)
        {
            lock (sync) wanted = s;
            wake.Release();
        }

        async Task RunAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using (var s = await FindAndOpenAsync(ct))
                    {
                        if (s != null)
                        {
                            lock (sync) wanted = null;
                            Raise(LinkChanged, LinkStatus.Connected);
                            await ServeAsync(s, ct);
                            Write("ligacao encerrada");
                        }
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception e) { Write("erro: " + e.Message); }

                while (retryNow.Wait(0)) { } // pedidos antigos, de quando ja estava procurando ou conectado
                try { await retryNow.WaitAsync(background ? BackgroundRetryDelay : RetryDelay, ct); }
                catch (OperationCanceledException) { }
            }
        }

        async Task ServeAsync(Session s, CancellationToken ct)
        {
            using (var both = CancellationTokenSource.CreateLinkedTokenSource(ct, s.Lost))
            {
                int silent = 0;
                // Reconectar custa dezenas de segundos: uma resposta perdida nao e motivo para soltar o fone.
                NoiseState? first = null;
                for (int i = 0; i < 4 && first == null && !both.IsCancellationRequested; i++) first = await s.QueryNoiseAsync(both.Token);
                if (first == null) throw new Exception("o fone nao respondeu a consulta de modo");
                await s.StartBatteryAsync();

                while (!both.IsCancellationRequested)
                {
                    bool asked;
                    try { asked = await wake.WaitAsync(PollInterval, both.Token); }
                    catch (OperationCanceledException) { return; }

                    NoiseState? w;
                    lock (sync) { w = wanted; wanted = null; }

                    if (w != null) await ApplyAsync(s, w.Value, both.Token);
                    else if (!asked)
                    {
                        // Garante que o widget acompanhe trocas feitas por toque no fone.
                        silent = await s.QueryNoiseAsync(both.Token) == null ? silent + 1 : 0;
                        await s.ReadBatteryAsync();
                        if (silent >= 3) throw new Exception("o fone parou de responder");
                    }
                }
            }
        }

        async Task ApplyAsync(Session s, NoiseState want, CancellationToken ct)
        {
            // O fone leva de 0,5 a 2,5 s para aplicar e so entao avisa o modo novo. Reenviar ou
            // consultar nesse meio tempo atrasa a transicao, entao: escreve uma vez e espera.
            var before = s.Noise;
            int seen = s.NoiseCount;
            await s.WriteAsync(QcyProtocol.SetNoise(want));
            var clock = Stopwatch.StartNew();
            long limit = 10000; // logo apos entrar no Adaptativo ele calibra e segura o proximo comando por ~6 s
            while (clock.ElapsedMilliseconds < limit)
            {
                await Task.Delay(40, ct);
                lock (sync) if (wanted != null) return; // chegou um clique mais novo
                if (s.NoiseCount == seen) continue;
                seen = s.NoiseCount;
                if (s.Noise.Equals(want)) { Raise(SetFinished, true); return; }
                // Recusa: o fone devolve imediatamente o modo em que ja estava.
                if (clock.ElapsedMilliseconds < 400 && s.Noise.Equals(before)) limit = 800;
            }
            var got = await s.QueryNoiseAsync(ct);
            Write("troca para " + want + " sem aviso; fone em " + got);
            Raise(SetFinished, got != null && got.Value.Equals(want));
        }

        async Task<Session> FindAndOpenAsync(CancellationToken ct)
        {
            var adapter = await Rt.Wait(BluetoothAdapter.GetDefaultAsync());
            var radio = adapter == null ? null : await Rt.Wait(adapter.GetRadioAsync());
            if (radio == null || radio.State != Windows.Devices.Radios.RadioState.On)
            {
                Raise(LinkChanged, LinkStatus.BluetoothOff);
                return null;
            }
            Raise(LinkChanged, LinkStatus.Searching);

            var found = await ScanAsync(ct);
            ulong address = found == null ? CachedAddress : found.Item1;
            var type = found == null ? CachedAddressType : found.Item2;
            Write(found == null ? "nenhum anuncio; endereco salvo " + address.ToString("X12") : "anuncio de " + address.ToString("X12"));
            if (address == 0) return null;

            Raise(LinkChanged, LinkStatus.Connecting);
            var s = await Session.OpenAsync(this, address, type, ct);
            if (s != null) { CachedAddress = address; CachedAddressType = type; }
            return s;
        }

        /// <summary>Procura um anuncio QCY cujo endereco classico esteja pareado neste PC (ignora fones de vizinhos).</summary>
        async Task<Tuple<ulong, BluetoothAddressType>> ScanAsync(CancellationToken ct)
        {
            var paired = new HashSet<ulong>();
            var list = await Rt.Wait(DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true)));
            foreach (var d in list)
            {
                // Id termina em "-aa:bb:cc:dd:ee:ff"
                int dash = d.Id.LastIndexOf('-');
                ulong a;
                if (dash >= 0 && ulong.TryParse(d.Id.Substring(dash + 1).Replace(":", ""),
                    System.Globalization.NumberStyles.HexNumber, null, out a)) paired.Add(a);
            }
            Write("pareados listados: " + paired.Count);

            var hit = new TaskCompletionSource<Tuple<ulong, BluetoothAddressType>>();
            var watcher = new BluetoothLEAdvertisementWatcher();
            watcher.ScanningMode = BluetoothLEScanningMode.Active;
            TypedEventHandler<BluetoothLEAdvertisementWatcher, BluetoothLEAdvertisementReceivedEventArgs> onAd = (w, e) =>
            {
                foreach (var m in e.Advertisement.ManufacturerData)
                {
                    if (m.CompanyId != QcyCompanyId) continue;
                    foreach (ulong a in QcyProtocol.AdvertisedAddresses(Rt.Bytes(m.Data)))
                        if (paired.Contains(a)) hit.TrySetResult(Tuple.Create(e.BluetoothAddress, e.BluetoothAddressType));
                }
            };
            watcher.Received += onAd;
            watcher.Start();
            try
            {
                await Task.WhenAny(hit.Task, Task.Delay(ScanTime, ct));
                ct.ThrowIfCancellationRequested();
                return hit.Task.IsCompleted ? hit.Task.Result : null;
            }
            finally
            {
                watcher.Stop();
                watcher.Received -= onAd;
            }
        }

        static void Raise<T>(Action<T> h, T v) { if (h != null) h(v); }
        void Write(string s) { Raise(Log, s); }

        /// <summary>Uma conexao GATT aberta.</summary>
        sealed class Session : IDisposable
        {
            static readonly Guid ServiceId = Id(0xA001), CommandId = Id(0x1001), NotifyId = Id(0x1002), BatteryId = Id(0x0008);

            readonly QcyClient owner;
            readonly CancellationTokenSource lost = new CancellationTokenSource();
            BluetoothLEDevice device;
            GattSession gatt;
            BluetoothLEPreferredConnectionParametersRequest linkRequest;
            readonly object linkSync = new object();
            int linkCount;
            bool disposed;
            GattDeviceService service;
            GattCharacteristic command, notify, battery;
            volatile TaskCompletionSource<NoiseState?> reply;
            NoiseState noise;
            volatile int noiseCount;

            /// <summary>Ultimo modo informado pelo fone e quantos avisos ja chegaram.</summary>
            public NoiseState Noise { get { return noise; } }
            public int NoiseCount { get { return noiseCount; } }

            public CancellationToken Lost { get { return lost.Token; } }

            Session(QcyClient owner) { this.owner = owner; }

            static Guid Id(int n) { return new Guid(n, 0, 0x1000, 0x80, 0, 0, 0x80, 0x5F, 0x9B, 0x34, 0xFB); }

            public static async Task<Session> OpenAsync(QcyClient owner, ulong address, BluetoothAddressType type, CancellationToken ct)
            {
                var s = new Session(owner);
                bool ok = false;
                try { ok = await s.ConnectAsync(address, type, ct); }
                finally { if (!ok) s.Dispose(); }
                return ok ? s : null;
            }

            async Task<bool> ConnectAsync(ulong address, BluetoothAddressType type, CancellationToken ct)
            {
                device = await Rt.Wait(BluetoothLEDevice.FromBluetoothAddressAsync(address, type));
                if (device == null) return false;
                owner.Write("aparelho aberto, enlace " + device.ConnectionStatus);
                device.ConnectionStatusChanged += OnLinkStatus;
                // Medido: no intervalo padrao do Windows a conexao chega a cair em ~0,3 s, sempre (0 de 39 tentativas
                // seguidas). Com o intervalo curto ela se estabelece. Vale enquanto o pedido nao for descartado.
                Prefer(BluetoothLEPreferredConnectionParameters.ThroughputOptimized);
                gatt = await Rt.Wait(GattSession.FromDeviceIdAsync(device.BluetoothDeviceId));
                gatt.MaintainConnection = true;

                // As primeiras tentativas podem cair no meio. Insistir na mesma sessao
                // e bem mais rapido do que descartar tudo e varrer de novo.
                var clock = Stopwatch.StartNew();
                while (clock.Elapsed < ConnectTime)
                {
                    ct.ThrowIfCancellationRequested();
                    string why;
                    try
                    {
                        why = await DiscoverAsync();
                        if (why == null) return true;
                    }
                    // Quando a conexao cai durante uma chamada, o Windows ora devolve erro, ora cancela por excecao.
                    catch (Exception e) { why = e.Message; }
                    owner.Write("tentativa falhou aos " + clock.ElapsedMilliseconds + " ms: " + why);
                    Release();
                    await Task.Delay(250, ct);
                }
                return false;
            }

            /// <summary>Abre o servico de controle e liga as notificacoes. Devolve null se deu certo, ou o motivo da falha.</summary>
            async Task<string> DiscoverAsync()
            {
                // O servico 7033 tambem tem 1001/1002: escolher primeiro o servico, depois a caracteristica.
                var sr = await Rt.Wait(device.GetGattServicesForUuidAsync(ServiceId, BluetoothCacheMode.Uncached));
                if (sr.Status != GattCommunicationStatus.Success || sr.Services.Count == 0) return "servico A001 " + sr.Status;
                service = sr.Services[0];
                owner.Write("servico ok");
                var cr = await Rt.Wait(service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached));
                foreach (var c in cr.Characteristics)
                {
                    if (c.Uuid == CommandId) command = c;
                    else if (c.Uuid == NotifyId) notify = c;
                    else if (c.Uuid == BatteryId) battery = c;
                }
                if (command == null || notify == null) return "caracteristicas " + cr.Status;
                owner.Write("caracteristicas ok");

                notify.ValueChanged += OnNotify;
                var st = await Rt.Wait(notify.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.Notify));
                if (st != GattCommunicationStatus.Success) return "notificacao " + st;
                owner.Write("notificacao ok");

                device.ConnectionStatusChanged += OnStatus;
                return device.ConnectionStatus == BluetoothConnectionStatus.Connected ? null : "caiu ao terminar";
            }

            /// <summary>Solta o servico, mantendo o aparelho para uma nova tentativa.</summary>
            void Release()
            {
                if (device != null) device.ConnectionStatusChanged -= OnStatus;
                if (notify != null) notify.ValueChanged -= OnNotify;
                if (battery != null) battery.ValueChanged -= OnBattery;
                if (service != null) service.Dispose();
                service = null;
                command = notify = battery = null;
            }

            /// <summary>Troca o perfil de enlace pedido ao Windows.</summary>
            void Prefer(BluetoothLEPreferredConnectionParameters p)
            {
                lock (linkSync)
                {
                    if (disposed) return;
                    if (linkRequest != null) linkRequest.Dispose();
                    linkRequest = device.RequestPreferredConnectionParameters(p);
                }
            }

            // Medido em teste alternado: mantendo o pedido rapido depois de conectar, o enlace caia no meio da
            // leitura dos servicos (6 quedas em 5 conexoes); trocando o pedido para o equilibrado, nenhuma em 11.
            // O motivo e desconhecido: o Windows continua informando 15 ms de intervalo e 2 s de limite.
            // Se o enlace cair, volta ao pedido rapido, sem o qual ele nao se estabelece.
            async void OnLinkStatus(BluetoothLEDevice d, object _)
            {
                try
                {
                    bool up = d.ConnectionStatus == BluetoothConnectionStatus.Connected;
                    owner.Write("enlace " + d.ConnectionStatus);
                    int mine = Interlocked.Increment(ref linkCount);
                    if (!up) { Prefer(BluetoothLEPreferredConnectionParameters.ThroughputOptimized); return; }
                    await Task.Delay(400); // as quedas de estabelecimento acontecem em ~0,1 s
                    if (mine == linkCount) Prefer(BluetoothLEPreferredConnectionParameters.Balanced);
                }
                catch (Exception e) { owner.Write("ajuste do enlace: " + e.Message); } // o aparelho pode ter sido descartado
            }

            void OnStatus(BluetoothLEDevice d, object _)
            {
                if (d.ConnectionStatus == BluetoothConnectionStatus.Disconnected) lost.Cancel();
            }

            void OnNotify(GattCharacteristic c, GattValueChangedEventArgs e)
            {
                var bytes = Rt.Bytes(e.CharacteristicValue);
                owner.Write("rx " + BitConverter.ToString(bytes));
                var n = QcyProtocol.ParseNoise(bytes);
                if (n == null) return;
                noise = n.Value;
                noiseCount++;
                var r = reply;
                if (r != null) r.TrySetResult(n);
                Raise(owner.NoiseChanged, n.Value);
            }

            void OnBattery(GattCharacteristic c, GattValueChangedEventArgs e) { Publish(Rt.Bytes(e.CharacteristicValue)); }

            void Publish(byte[] raw)
            {
                var b = QcyProtocol.ParseBattery(raw);
                if (b != null) Raise(owner.BatteryChanged, b.Value);
            }

            /// <summary>Liga os avisos de bateria e le a primeira vez. Se falhar, a leitura periodica cobre.</summary>
            public async Task StartBatteryAsync()
            {
                if (battery == null) return;
                try
                {
                    battery.ValueChanged += OnBattery;
                    await ReadBatteryAsync();
                    await Rt.Wait(battery.WriteClientCharacteristicConfigurationDescriptorAsync(
                        GattClientCharacteristicConfigurationDescriptorValue.Notify));
                }
                catch (Exception e) { owner.Write("bateria: " + e.Message); }
            }

            public async Task ReadBatteryAsync()
            {
                if (battery == null) return;
                var r = await Rt.Wait(battery.ReadValueAsync(BluetoothCacheMode.Uncached));
                if (r.Status == GattCommunicationStatus.Success) Publish(Rt.Bytes(r.Value));
            }

            /// <summary>Pergunta o modo atual; null se o fone nao responder em 1,5 s.</summary>
            public async Task<NoiseState?> QueryNoiseAsync(CancellationToken ct)
            {
                var r = new TaskCompletionSource<NoiseState?>();
                reply = r;
                await WriteAsync(QcyProtocol.QueryNoise());
                await Task.WhenAny(r.Task, Task.Delay(1500, ct));
                reply = null;
                return r.Task.IsCompleted ? r.Task.Result : null;
            }

            public async Task WriteAsync(byte[] frame)
            {
                owner.Write("tx " + BitConverter.ToString(frame));
                var w = new DataWriter();
                w.WriteBytes(frame);
                // 1001 so aceita escrita sem resposta.
                var st = await Rt.Wait(command.WriteValueAsync(w.DetachBuffer(), GattWriteOption.WriteWithoutResponse));
                if (st != GattCommunicationStatus.Success) throw new Exception("escrita falhou: " + st);
            }

            public void Dispose()
            {
                Release();
                if (gatt != null) gatt.Dispose();
                lock (linkSync)
                {
                    disposed = true;
                    if (linkRequest != null) linkRequest.Dispose();
                }
                if (device != null)
                {
                    device.ConnectionStatusChanged -= OnLinkStatus;
                    device.Dispose();
                }
            }
        }
    }

    /// <summary>Ponte WinRT -> Task, sem depender do Windows.winmd do SDK.</summary>
    static class Rt
    {
        public static Task<R> Wait<R>(IAsyncOperation<R> op)
        {
            var tcs = new TaskCompletionSource<R>();
            op.Completed = (o, st) => Task.Run(() =>
            {
                try
                {
                    if (st == AsyncStatus.Canceled) tcs.TrySetCanceled();
                    else if (st == AsyncStatus.Error) tcs.TrySetException(o.ErrorCode ?? new Exception("erro WinRT"));
                    else tcs.TrySetResult(o.GetResults());
                }
                catch (Exception e) { tcs.TrySetException(e); }
            });
            return tcs.Task;
        }

        public static byte[] Bytes(IBuffer b)
        {
            if (b == null || b.Length == 0) return new byte[0];
            var r = new byte[b.Length];
            DataReader.FromBuffer(b).ReadBytes(r);
            return r;
        }
    }
}
