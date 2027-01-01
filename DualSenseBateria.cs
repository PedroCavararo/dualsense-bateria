// Mostra a bateria do DualSense (PS5) na bandeja do Windows.
// Compatível com o compilador C# 5 que já vem no Windows (veja compilar.bat).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace DualSenseBateria
{
    // Situação da bateria informada pelo controle.
    enum Estado { Descarregando, Carregando, Cheia, Erro }

    // Resultado da leitura de um controle: qual é, como está conectado e quanta carga tem.
    class Leitura
    {
        public string Modelo;
        public string Conexao;
        public string Caminho;   // endereço do dispositivo no Windows, usado para desligar
        public bool Ok;          // false = controle encontrado, mas sem dados
        public int Porcento;
        public Estado Estado;

        // Monta o texto usado no menu e na dica do ícone, ex.: "DualSense (USB): 75%".
        public string Descricao()
        {
            string nome = Modelo + " (" + Conexao + "): ";
            if (!Ok) return nome + "sem leitura";
            switch (Estado)
            {
                case Estado.Carregando: return nome + Porcento + "%, carregando";
                case Estado.Cheia: return nome + "100%, carga completa";
                case Estado.Erro: return nome + "erro de carga";
                default: return nome + Porcento + "%";
            }
        }
    }

    // Interpretação dos pacotes do controle.
    // Posições conferidas com o driver hid-playstation do Linux.
    static class Protocolo
    {
        // Tamanho, em bytes, do pacote que o controle envia em cada tipo de conexão.
        public const int TamanhoUsb = 64;
        public const int TamanhoBt = 78;

        // Devolve a posição do byte de bateria, ou -1 se o pacote não serve.
        static int PosicaoBateria(byte[] d, int n)
        {
            // USB: o pacote 0x01 traz a bateria no byte 53.
            if (n == TamanhoUsb && d[0] == 0x01) return 53;
            // Bluetooth: o pacote 0x31 tem um byte extra no início, então a bateria fica no 54.
            if (n == TamanhoBt && d[0] == 0x31 && CrcValido(d)) return 54;
            return -1; // inclui o pacote Bluetooth simples (0x01), que não traz a bateria
        }

        // Extrai carga e estado do pacote e grava em r. Devolve false se o pacote não traz bateria.
        public static bool Interpretar(byte[] d, int n, Leitura r)
        {
            int p = PosicaoBateria(d, n);
            if (p < 0) return false;
            // O controle informa faixas de 10%; usamos o meio da faixa.
            int nivel = Math.Min((d[p] & 0x0F) * 10 + 5, 100);
            // Os 4 bits baixos são o nível (0 a 10); os 4 altos, usados aqui, são o estado da carga.
            switch (d[p] >> 4)
            {
                case 0: r.Estado = Estado.Descarregando; r.Porcento = nivel; break;
                case 1: r.Estado = Estado.Carregando; r.Porcento = nivel; break;
                case 2: r.Estado = Estado.Cheia; r.Porcento = 100; break;
                default: r.Estado = Estado.Erro; r.Porcento = 0; break;
            }
            r.Ok = true;
            return true;
        }

        // Os 4 últimos bytes do pacote Bluetooth são um CRC-32 que detecta dados corrompidos.
        // O cálculo inclui um byte 0xA1 antes dos dados, exigido pelo protocolo.
        static bool CrcValido(byte[] d)
        {
            uint c = Passo(0xFFFFFFFF, 0xA1);
            for (int i = 0; i < TamanhoBt - 4; i++) c = Passo(c, d[i]);
            return ~c == BitConverter.ToUInt32(d, TamanhoBt - 4);
        }

        // Acrescenta um byte ao cálculo do CRC-32, processando bit a bit.
        static uint Passo(uint c, byte b)
        {
            c ^= b;
            for (int i = 0; i < 8; i++) c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320 : c >> 1;
            return c;
        }
    }

    // Desliga o controle encerrando a conexão Bluetooth: sem ela, o DualSense se apaga sozinho.
    // Pelo cabo USB não há comando equivalente.
    static class Desligamento
    {
        // Devolve null se deu certo ou a explicação do erro.
        public static string Desligar(string caminho)
        {
            ulong endereco = LerEndereco(caminho);
            if (endereco == 0) return "Não foi possível descobrir o endereço Bluetooth do controle.";

            // Tenta em cada adaptador Bluetooth do PC até achar o que está ligado ao controle.
            int tamanho = 4; // BLUETOOTH_FIND_RADIO_PARAMS só tem o próprio tamanho
            IntPtr radio;
            IntPtr busca = Nativo.BluetoothFindFirstRadio(ref tamanho, out radio);
            if (busca == IntPtr.Zero) return "Nenhum adaptador Bluetooth encontrado.";
            int erro = 0;
            try
            {
                do
                {
                    int lidos;
                    bool ok = Nativo.DeviceIoControl(radio, 0x41000C /* IOCTL_BTH_DISCONNECT_DEVICE */,
                        ref endereco, 8, IntPtr.Zero, 0, out lidos, IntPtr.Zero);
                    if (!ok) erro = Marshal.GetLastWin32Error();
                    Nativo.CloseHandle(radio);
                    if (ok) return null;
                }
                while (Nativo.BluetoothFindNextRadio(busca, out radio));
            }
            finally { Nativo.BluetoothFindRadioClose(busca); }
            return "O Windows recusou a desconexão (erro " + erro + ").";
        }

        static ulong LerEndereco(string caminho)
        {
            // No Bluetooth, o número de série do dispositivo é o próprio endereço do controle.
            using (SafeFileHandle h = Nativo.CreateFile(caminho, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                var texto = new StringBuilder(126);
                if (!h.IsInvalid && Nativo.HidD_GetSerialNumberString(h, texto, texto.Capacity * 2))
                {
                    ulong e = DeSerie(texto.ToString());
                    if (e != 0) return e;
                }
            }
            // Plano B: pedir o endereço ao controle, pelo relatório de pareamento (0x09).
            using (SafeFileHandle h = Nativo.CreateFile(caminho, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                var b = new byte[64];
                b[0] = 0x09;
                return !h.IsInvalid && Nativo.HidD_GetFeature(h, b, b.Length) ? DoRelatorio(b) : 0;
            }
        }

        // "a0ab51123456" ou "a0:ab:51:12:34:56" vira 0xA0AB51123456. Devolve 0 se for inválido.
        public static ulong DeSerie(string serie)
        {
            string s = serie.Trim().Replace(":", "").Replace("-", "");
            ulong e;
            return s.Length == 12 && ulong.TryParse(s, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out e) ? e : 0;
        }

        // Bytes 1 a 6 do relatório: o endereço, do byte menos significativo para o mais significativo.
        public static ulong DoRelatorio(byte[] b)
        {
            ulong e = 0;
            for (int i = 6; i >= 1; i--) e = (e << 8) | b[i];
            return e;
        }
    }

    // Acesso ao controle pela API HID do Windows.
    static class Controle
    {
        // Lê todos os DualSense conectados. O log é opcional e só é usado no diagnóstico.
        public static List<Leitura> LerTodos(StringBuilder log)
        {
            var lista = new List<Leitura>();
            foreach (string caminho in Caminhos())
            {
                Leitura r = Ler(caminho, log);
                if (r != null) lista.Add(r);
            }
            return lista;
        }

        // Lê um dispositivo. Devolve null se ele não for um DualSense.
        static Leitura Ler(string caminho, StringBuilder log)
        {
            string c = caminho.ToLowerInvariant();
            // USB usa "vid_054c&pid_0ce6"; Bluetooth usa "vid&0002054c_pid&0ce6".
            // 054C é o código da Sony (VID). O PID identifica o modelo: 0CE6 ou 0DF2 (Edge).
            if (!c.Contains("054c")) return null;
            var r = new Leitura();
            r.Caminho = caminho;
            if (c.Contains("pid_0ce6") || c.Contains("pid&0ce6")) r.Modelo = "DualSense";
            else if (c.Contains("pid_0df2") || c.Contains("pid&0df2")) r.Modelo = "DualSense Edge";
            else return null;
            // O formato do caminho também revela o tipo de conexão.
            r.Conexao = c.Contains("pid&") ? "Bluetooth" : "USB";

            int entrada, recurso;
            // Acesso 0: abre só para consultar as características, sem ler dados.
            using (SafeFileHandle h = Nativo.CreateFile(caminho, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid || !Tamanhos(h, out entrada, out recurso))
                {
                    Anotar(log, r, "não foi possível consultar, erro " + Marshal.GetLastWin32Error());
                    return r;
                }
            }
            Anotar(log, r, "entrada=" + entrada + " recurso=" + recurso);
            // Tamanho desconhecido: não arrisca interpretar; o ícone mostrará "?".
            if (entrada != Protocolo.TamanhoUsb && entrada != Protocolo.TamanhoBt) return r;

            // Primeira tentativa: apenas ouvir, sem enviar nenhum pedido ao controle.
            if (Escutar(caminho, entrada, 700, r, log)) return r;

            if (entrada == Protocolo.TamanhoBt)
            {
                // No Bluetooth o controle começa num modo simples, sem bateria.
                // Ler a calibração (0x05) faz com que passe a enviar o pacote completo.
                using (SafeFileHandle h = Abrir(caminho, 0))
                {
                    var b = new byte[Math.Max(recurso, 41)];
                    // O primeiro byte diz ao Windows qual relatório queremos ler.
                    b[0] = 0x05;
                    bool ok = !h.IsInvalid && Nativo.HidD_GetFeature(h, b, b.Length);
                    Anotar(log, r, "modo completo: " + (ok ? "ok" : "falhou, erro " + Marshal.GetLastWin32Error()));
                }
                // Segunda tentativa, agora esperando o pacote completo.
                Escutar(caminho, entrada, 2000, r, log);
            }
            return r;
        }

        // Ouve os pacotes do controle até achar um com a bateria ou acabar o tempo limite.
        // A leitura é assíncrona para o programa não travar se o controle parar de responder.
        static bool Escutar(string caminho, int tamanho, int limiteMs, Leitura r, StringBuilder log)
        {
            SafeFileHandle h = Abrir(caminho, 0x40000000 /* FILE_FLAG_OVERLAPPED */);
            if (h.IsInvalid)
            {
                Anotar(log, r, "não abriu, erro " + Marshal.GetLastWin32Error());
                h.Dispose();
                return false;
            }
            string visto = "nenhum pacote";
            try
            {
                using (var fs = new FileStream(h, FileAccess.Read, 1, true))
                {
                    var b = new byte[tamanho];
                    int inicio = Environment.TickCount;
                    while (true)
                    {
                        // Quanto ainda falta do tempo limite.
                        int resta = limiteMs - (Environment.TickCount - inicio);
                        if (resta <= 0) break;
                        IAsyncResult a = fs.BeginRead(b, 0, tamanho, null, null);
                        // Espera chegar um pacote; se o tempo acabar, desiste.
                        if (!a.AsyncWaitHandle.WaitOne(resta))
                        {
                            fs.Close(); // cancela a leitura pendente
                            try { fs.EndRead(a); } catch (Exception) { }
                            break;
                        }
                        // Conclui a leitura; n é a quantidade de bytes recebidos.
                        int n = fs.EndRead(a);
                        if (n <= 0) break;
                        visto = "pacote 0x" + b[0].ToString("X2") + " com " + n + " bytes";
                        if (Protocolo.Interpretar(b, n, r))
                        {
                            Anotar(log, r, visto + ", byte de bateria 0x" + b[n == 64 ? 53 : 54].ToString("X2"));
                            return true;
                        }
                    }
                }
            }
            catch (IOException e) { visto += ", " + e.Message; }
            catch (ObjectDisposedException) { }
            catch (OperationCanceledException) { }
            catch (UnauthorizedAccessException e) { visto += ", " + e.Message; }
            Anotar(log, r, "sem bateria (" + visto + ")");
            return false;
        }

        // Abre o controle só para leitura e compartilhado, para não atrapalhar os jogos.
        static SafeFileHandle Abrir(string caminho, uint flags)
        {
            return Nativo.CreateFile(caminho, 0x80000000 /* leitura */, 3 /* compartilhado */,
                IntPtr.Zero, 3, flags, IntPtr.Zero);
        }

        // Pergunta ao Windows o tamanho dos pacotes de entrada e dos relatórios de recurso.
        static bool Tamanhos(SafeFileHandle h, out int entrada, out int recurso)
        {
            entrada = recurso = 0;
            IntPtr dados;
            if (!Nativo.HidD_GetPreparsedData(h, out dados)) return false;
            try
            {
                var caps = new ushort[32]; // HIDP_CAPS
                // 0x00110000 é o código de sucesso (HIDP_STATUS_SUCCESS).
                if (Nativo.HidP_GetCaps(dados, caps) != 0x00110000) return false;
                // Posições dos campos InputReportByteLength e FeatureReportByteLength na estrutura.
                entrada = caps[2];
                recurso = caps[4];
                return true;
            }
            finally { Nativo.HidD_FreePreparsedData(dados); }
        }

        // Acrescenta uma linha ao diagnóstico, se ele tiver sido pedido.
        static void Anotar(StringBuilder log, Leitura r, string texto)
        {
            if (log != null) log.AppendLine(r.Modelo + " (" + r.Conexao + "): " + texto);
        }

        // Lista o caminho de todos os dispositivos HID conectados (teclados, mouses, controles...).
        static List<string> Caminhos()
        {
            var lista = new List<string>();
            Guid hid;
            Nativo.HidD_GetHidGuid(out hid);
            IntPtr conjunto = Nativo.SetupDiGetClassDevs(ref hid, null, IntPtr.Zero, 0x12 /* presentes */);
            if (conjunto == new IntPtr(-1)) return lista;
            try
            {
                var item = new Nativo.InterfaceData();
                item.cbSize = Marshal.SizeOf(typeof(Nativo.InterfaceData));
                for (int i = 0; Nativo.SetupDiEnumDeviceInterfaces(conjunto, IntPtr.Zero, ref hid, i, ref item); i++)
                {
                    int tamanho;
                    // A primeira chamada só descobre o tamanho necessário; a segunda, abaixo, busca o caminho.
                    Nativo.SetupDiGetDeviceInterfaceDetail(conjunto, ref item, IntPtr.Zero, 0, out tamanho, IntPtr.Zero);
                    if (tamanho <= 0) continue;
                    IntPtr p = Marshal.AllocHGlobal(tamanho);
                    try
                    {
                        // Tamanho do cabeçalho da estrutura: 8 em 64 bits, 6 em 32 bits.
                        Marshal.WriteInt32(p, IntPtr.Size == 8 ? 8 : 6);
                        if (Nativo.SetupDiGetDeviceInterfaceDetail(conjunto, ref item, p, tamanho, out tamanho, IntPtr.Zero))
                            // O texto do caminho começa depois dos 4 bytes do campo cbSize.
                            lista.Add(Marshal.PtrToStringUni(new IntPtr(p.ToInt64() + 4)));
                    }
                    // Memória alocada manualmente precisa ser liberada manualmente.
                    finally { Marshal.FreeHGlobal(p); }
                }
            }
            finally { Nativo.SetupDiDestroyDeviceInfoList(conjunto); }
            return lista;
        }
    }

    // Desenha o ícone da bandeja.
    static class Desenho
    {
        // Número em cima (com um raio ao lado, se estiver no carregador), barra colorida embaixo.
        // r == null: sem controle.
        public static Bitmap Criar(Leitura r, int t, bool temaClaro)
        {
            var bmp = new Bitmap(t, t);
            // Texto escuro na barra clara e branco na barra escura.
            Color texto = temaClaro ? Color.FromArgb(30, 30, 30) : Color.White;
            Color cinza = Color.FromArgb(140, 140, 140);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                bool valido = r != null && r.Ok && r.Estado != Estado.Erro;
                int barra = Math.Max(3, t * 3 / 16);
                // "–" = sem controle, "?" = controle sem leitura, número = porcentagem.
                string s = r == null ? "–" : valido ? r.Porcento.ToString() : "?";
                float altura = t - barra - Math.Max(1, t / 16);
                float raio = 0; // largura reservada para o raio
                // Carregando ou já cheia: nos dois casos o controle está ligado ao carregador.
                if (valido && r.Estado != Estado.Descarregando)
                {
                    raio = t * 6 / 16f;
                    // Amarelo no tema escuro; laranja no claro, onde o amarelo sumiria.
                    Color cor = temaClaro ? Color.FromArgb(215, 130, 0) : Color.FromArgb(255, 210, 50);
                    Raio(g, new RectangleF(t - raio, 0, raio, altura), cor);
                }
                Escrever(g, s, new RectangleF(0, 0, t - raio, altura), r == null ? cinza : texto);

                using (var fundo = new SolidBrush(Color.FromArgb(110, cinza)))
                    g.FillRectangle(fundo, 0, t - barra, t, barra);
                if (valido)
                {
                    // A largura da barra acompanha a porcentagem.
                    int largura = Math.Max(1, (int)Math.Round(t * r.Porcento / 100.0));
                    using (var cor = new SolidBrush(Cor(r)))
                        g.FillRectangle(cor, 0, t - barra, largura, barra);
                }
            }
            return bmp;
        }

        // Azul: carregando ou cheia. Vermelho: até 15%. Amarelo: até 35%. Verde: acima disso.
        static Color Cor(Leitura r)
        {
            if (r.Estado != Estado.Descarregando) return Color.FromArgb(60, 150, 255);
            if (r.Porcento <= 15) return Color.FromArgb(240, 70, 70);
            if (r.Porcento <= 35) return Color.FromArgb(245, 180, 40);
            return Color.FromArgb(70, 200, 100);
        }

        // Desenha o raio preenchendo a área.
        static void Raio(Graphics g, RectangleF area, Color cor)
        {
            // Pontos do contorno, em fração da largura e da altura.
            float[] v = { .70f, 0, 0, .58f, .42f, .58f, .28f, 1, 1, .40f, .58f, .40f };
            var p = new PointF[v.Length / 2];
            for (int i = 0; i < p.Length; i++)
                p[i] = new PointF(area.X + v[2 * i] * area.Width, area.Y + v[2 * i + 1] * area.Height);
            using (var pincel = new SolidBrush(cor)) g.FillPolygon(pincel, p);
        }

        // Escreve o texto esticado para ocupar toda a área, porque o ícone é muito pequeno.
        static void Escrever(Graphics g, string s, RectangleF area, Color cor)
        {
            using (var p = new GraphicsPath())
            using (var familia = new FontFamily("Arial"))
            using (var pincel = new SolidBrush(cor))
            {
                // Converte o texto em contorno para poder medir e redimensionar com precisão.
                p.AddString(s, familia, (int)FontStyle.Bold, 100, PointF.Empty, StringFormat.GenericTypographic);
                RectangleF b = p.GetBounds();
                float ex = area.Width / b.Width, ey = area.Height / b.Height;
                // Um caractere sozinho mantém a proporção, para não ficar largo demais.
                if (s.Length == 1) ex = ey = Math.Min(ex * 0.6f, ey);
                var m = new Matrix();
                // A última operação é aplicada primeiro: leva à origem, redimensiona e centraliza.
                m.Translate(area.X + (area.Width - b.Width * ex) / 2, area.Y + (area.Height - b.Height * ey) / 2);
                m.Scale(ex, ey);
                m.Translate(-b.X, -b.Y);
                p.Transform(m);
                g.FillPath(pincel, p);
            }
        }
    }

    // Janela invisível: dona do ícone e avisada quando um dispositivo entra ou sai.
    class Bandeja : Form
    {
        // Chave do Registro com os programas que abrem junto com o Windows.
        const string ChaveRun = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Nome = "DualSenseBateria";
        // Intervalo entre as leituras automáticas (30 segundos).
        const int IntervaloMs = 30000;

        readonly NotifyIcon icone = new NotifyIcon();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly ToolStripMenuItem iniciar = new ToolStripMenuItem("Iniciar com o Windows");
        readonly System.Windows.Forms.Timer periodico = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer mudanca = new System.Windows.Forms.Timer();
        List<Leitura> leituras = new List<Leitura>();
        // lendo: há uma leitura em andamento. repetir: pediram outra enquanto isso.
        bool lendo, repetir;
        // Carga no último aviso de bateria fraca; evita repetir a mesma notificação.
        int ultimoAviso = 100;

        public Bandeja()
        {
            // Acessar Handle cria a janela, necessária para receber mensagens do Windows.
            IntPtr forcaCriacao = Handle;
            GC.KeepAlive(forcaCriacao);
            // Remonta o menu sempre que ele é aberto, para mostrar dados atuais.
            menu.Opening += delegate { MontarMenu(); };
            iniciar.Click += delegate { AlternarInicio(); };
            MontarMenu();
            icone.ContextMenuStrip = menu;
            icone.DoubleClick += delegate { Atualizar(); };
            Mostrar();
            icone.Visible = true;

            // Timer das leituras automáticas.
            periodico.Interval = IntervaloMs;
            periodico.Tick += delegate { Atualizar(); };
            periodico.Start();
            // Espera 1,5 s após conectar ou desconectar algo, até o Windows terminar de configurar.
            mudanca.Interval = 1500;
            mudanca.Tick += delegate { mudanca.Stop(); Atualizar(); };
            Atualizar();
        }

        // Impede que a janela apareça na tela.
        protected override void SetVisibleCore(bool v) { base.SetVisibleCore(false); }

        // Recebe as mensagens do Windows; aqui interessa a de dispositivo conectado ou removido.
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0219 /* WM_DEVICECHANGE */ && mudanca != null) { mudanca.Stop(); mudanca.Start(); }
            base.WndProc(ref m);
        }

        // Inicia uma leitura em segundo plano, para a interface não travar.
        void Atualizar()
        {
            if (lendo) { repetir = true; return; }
            lendo = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<Leitura> novas;
                try { novas = Controle.LerTodos(null); }
                catch (Exception) { novas = new List<Leitura>(); }
                // Só a thread da interface pode mexer no ícone, então o resultado volta para ela.
                try { BeginInvoke((MethodInvoker)delegate { Receber(novas); }); }
                catch (InvalidOperationException) { } // programa fechando
            });
        }

        // Guarda as novas leituras e atualiza o ícone e os avisos.
        void Receber(List<Leitura> novas)
        {
            lendo = false;
            leituras = novas;
            Mostrar();
            Avisar();
            if (repetir) { repetir = false; Atualizar(); }
        }

        // Com mais de um controle, o ícone mostra o de menor carga.
        Leitura Principal()
        {
            Leitura menor = null;
            foreach (Leitura r in leituras)
                if (menor == null || (r.Ok && (!menor.Ok || r.Porcento < menor.Porcento))) menor = r;
            return menor;
        }

        // Atualiza o desenho do ícone e o texto que aparece ao passar o mouse.
        void Mostrar()
        {
            Leitura r = Principal();
            string texto = r == null ? "DualSense desconectado" : r.Descricao();
            // O Windows limita esse texto a 63 caracteres.
            icone.Text = texto.Length > 63 ? texto.Substring(0, 63) : texto;

            Icon antigo = icone.Icon;
            using (Bitmap bmp = Desenho.Criar(r, SystemInformation.SmallIconSize.Width, TemaClaro()))
            {
                IntPtr h = bmp.GetHicon();
                using (Icon temporario = Icon.FromHandle(h)) icone.Icon = (Icon)temporario.Clone();
                // Clone de um ícone vindo de handle copia a imagem; o original pode ser liberado.
                Nativo.DestroyIcon(h);
            }
            // Libera o ícone anterior para não acumular memória.
            if (antigo != null) antigo.Dispose();
        }

        // Notifica bateria fraca em 15% e de novo em 5%.
        void Avisar()
        {
            Leitura r = Principal();
            if (r == null || !r.Ok) return;
            // Carregando ou acima de 15%: libera o próximo aviso.
            if (r.Estado != Estado.Descarregando || r.Porcento > 15) { ultimoAviso = 100; return; }
            if (r.Porcento >= ultimoAviso) return;
            ultimoAviso = r.Porcento;
            icone.ShowBalloonTip(5000, "Bateria fraca", r.Descricao() + ". Conecte o carregador.", ToolTipIcon.Warning);
        }

        // Monta o menu do botão direito.
        void MontarMenu()
        {
            menu.Items.Clear();
            if (leituras.Count == 0) menu.Items.Add("DualSense desconectado").Enabled = false;
            foreach (Leitura r in leituras) menu.Items.Add(r.Descricao()).Enabled = false;
            menu.Items.Add(new ToolStripSeparator());
            foreach (Leitura r in leituras) menu.Items.Add(ItemDesligar(r));
            menu.Items.Add("Atualizar agora", null, delegate { Atualizar(); });
            iniciar.Checked = IniciaComWindows();
            menu.Items.Add(iniciar);
            menu.Items.Add("Copiar diagnóstico", null, delegate { Diagnostico(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Sair", null, delegate { icone.Visible = false; Application.Exit(); });
        }

        // Item "Desligar" de um controle. Com mais de um conectado, a carga ajuda a saber qual é.
        ToolStripMenuItem ItemDesligar(Leitura r)
        {
            string nome = "Desligar " + r.Modelo;
            if (leituras.Count > 1 && r.Ok) nome += " (" + r.Porcento + "%)";
            bool bluetooth = r.Conexao == "Bluetooth";
            if (!bluetooth) nome += " (só no Bluetooth)";
            var item = new ToolStripMenuItem(nome);
            item.Enabled = bluetooth;
            item.Click += delegate { Desligar(r); };
            return item;
        }

        // Desliga em segundo plano, porque o Windows pode demorar a responder.
        void Desligar(Leitura r)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                string erro;
                try { erro = Desligamento.Desligar(r.Caminho); }
                catch (Exception e) { erro = e.Message; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (erro != null)
                            icone.ShowBalloonTip(5000, "Não deu para desligar o " + r.Modelo, erro, ToolTipIcon.Error);
                        // Relê daqui a pouco, quando o Windows já tiver percebido a desconexão.
                        mudanca.Stop();
                        mudanca.Start();
                    });
                }
                catch (InvalidOperationException) { } // programa fechando
            });
        }

        // Faz uma leitura detalhada, copia o resultado e o mostra na tela.
        void Diagnostico()
        {
            var log = new StringBuilder();
            log.AppendLine("Windows " + Environment.OSVersion.Version);
            try
            {
                if (Controle.LerTodos(log).Count == 0) log.AppendLine("Nenhum DualSense encontrado.");
            }
            catch (Exception e) { log.AppendLine(e.ToString()); }
            try { Clipboard.SetText(log.ToString()); } catch (ExternalException) { }
            MessageBox.Show(log.ToString(), "Diagnóstico (já copiado)");
        }

        // Verifica se o programa está na lista de inicialização do Windows.
        static bool IniciaComWindows()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(ChaveRun))
                return k != null && k.GetValue(Nome) != null;
        }

        // Liga ou desliga a inicialização com o Windows.
        static void AlternarInicio()
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(ChaveRun))
            {
                if (k.GetValue(Nome) != null) k.DeleteValue(Nome, false);
                else k.SetValue(Nome, "\"" + Application.ExecutablePath + "\"");
            }
        }

        // Lê no Registro se a barra de tarefas usa o tema claro.
        static bool TemaClaro()
        {
            object v = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "SystemUsesLightTheme", 0);
            return v is int && (int)v == 1;
        }
    }

    static class Programa
    {
        // Exigido pelo Windows Forms, inclusive para usar a área de transferência.
        [STAThread]
        static void Main()
        {
            bool primeiro;
            // O Mutex impede que duas cópias do programa rodem ao mesmo tempo.
            using (var trava = new Mutex(true, "DualSenseBateria.Instancia", out primeiro))
            {
                if (!primeiro) return;
                // Mantém o ícone nítido em telas com escala acima de 100%.
                Nativo.SetProcessDPIAware();
                Application.EnableVisualStyles();
                // Mantém o programa rodando até alguém clicar em "Sair".
                using (var b = new Bandeja()) Application.Run(new ApplicationContext());
                GC.KeepAlive(trava);
            }
        }
    }

    // Declarações das funções do Windows que o C# não oferece prontas (P/Invoke).
    static class Nativo
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct InterfaceData { public int cbSize; public Guid classe; public int flags; public IntPtr reservado; }

        // hid.dll: conversa com dispositivos HID, como controles e teclados.
        [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool HidD_GetFeature(SafeFileHandle h, byte[] b, int n);
        [DllImport("hid.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool HidD_GetSerialNumberString(SafeFileHandle h, StringBuilder texto, int bytes);
        [DllImport("hid.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr dados);
        [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool HidD_FreePreparsedData(IntPtr dados);
        [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr dados, [Out] ushort[] caps);

        // setupapi.dll: lista os dispositivos conectados.
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid g, string e, IntPtr janela, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr c, IntPtr d, ref Guid g, int i, ref InterfaceData item);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr c, ref InterfaceData item, IntPtr p, int n, out int precisa, IntPtr d);
        [DllImport("setupapi.dll")] public static extern bool SetupDiDestroyDeviceInfoList(IntPtr c);

        // bthprops.cpl: lista os adaptadores Bluetooth do PC.
        [DllImport("bthprops.cpl", SetLastError = true)]
        public static extern IntPtr BluetoothFindFirstRadio(ref int parametros, out IntPtr radio);
        [DllImport("bthprops.cpl", SetLastError = true)]
        public static extern bool BluetoothFindNextRadio(IntPtr busca, out IntPtr radio);
        [DllImport("bthprops.cpl")] public static extern bool BluetoothFindRadioClose(IntPtr busca);

        // kernel32.dll e user32.dll: abrir o dispositivo, enviar comandos, liberar ícones e ajustar o DPI.
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(IntPtr h, uint codigo, ref ulong entrada, int tamEntrada,
            IntPtr saida, int tamSaida, out int lidos, IntPtr overlapped);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern SafeFileHandle CreateFile(string nome, uint acesso, uint partilha, IntPtr s, uint modo, uint flags, IntPtr m);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    }
}
