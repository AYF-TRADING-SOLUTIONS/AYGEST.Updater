using Newtonsoft.Json;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AYGEST.Updater
{
    public partial class UpdaterForm : Form
    {
        //Downalod teste: https://github.com/AYF-TRADING-SOLUTIONS/AYGEST.Updater/releases/latest/download/AYGEST_UPDATE_1.0.2.exe
        // Repo público de updates (o teu)
        // Base: https://github.com/AYF-TRADING-SOLUTIONS/AYGEST.Updater/releases/latest/download/
        private const string ReleasesBase =
            "https://github.com/AYF-TRADING-SOLUTIONS/AYGEST.Updater/releases/";

        // «--canal=online|opcional» (23/12/2026): de que release se lê o version.json e o instalador. Só estes dois nomes e
        // nunca um endereço por argumento: o Updater corre como administrador e executa o que descarrega.
        private string _canal = null;

        private string DownloadBase
        {
            get { return ReleasesBase + (_canal == null ? "latest/download/" : "download/" + _canal + "/"); }
        }

        private const string AppExeName = "AYGEST ERP.exe";
        private static readonly string InstallDir = @"C:\AYF\AYGEST";
        private static readonly string UpdaterDir = @"C:\AYF\Updater";
        private static readonly string WorkDir = Path.Combine(UpdaterDir, "work");

        /// <summary>
        /// Sinal em ficheiro que substitui o argumento <c>--updated</c>: o AYGEST é
        /// relançado pelo Explorador (para não herdar a elevação do Updater) e o
        /// Explorador não encaminha argumentos. Fica em <c>C:\AYF\Updater</c>, e não em
        /// <c>work</c>, para não ser apanhado por limpezas da pasta de trabalho.
        /// </summary>
        internal static readonly string FicheiroSinalActualizado =
            Path.Combine(UpdaterDir, "actualizado.flag");

        private bool _restart = false;
        private int? _parentPid = null;

        // «--autorizada=<versão>»: a versão que o AYGEST confirmou que a licença deixa instalar (níveis de actualização,
        // 07/12/2026). Sem ela só se instalam releases gerais e correctivas.
        private string _versaoAutorizada = null;
        private bool _allowClose = false;
        public UpdaterForm(string[] args)
        {
            InitializeComponent();
            ParseArgs(args);

            Directory.CreateDirectory(UpdaterDir);
            Directory.CreateDirectory(WorkDir);

            progressBar.Value = 0;
            btnCloseAction.Enabled = false;

            borderlessForm.DragForm = true;
            borderlessForm.DockIndicatorTransparencyValue = 0.6;
            borderlessForm.TransparentWhileDrag = true;

            // TLS 1.2 para GitHub (net48)
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        }
        private void ParseArgs(string[] args)
        {
            foreach (var a in args ?? new string[0])
            {
                if (a.Equals("--restart", StringComparison.OrdinalIgnoreCase))
                    _restart = true;

                if (a.Equals("--canal=online", StringComparison.OrdinalIgnoreCase))
                    _canal = "online";

                if (a.Equals("--canal=opcional", StringComparison.OrdinalIgnoreCase))
                    _canal = "opcional";

                if (a.StartsWith("--autorizada=", StringComparison.OrdinalIgnoreCase))
                    _versaoAutorizada = a.Substring("--autorizada=".Length).Trim();

                if (a.StartsWith("--parentPid=", StringComparison.OrdinalIgnoreCase))
                {
                    var s = a.Substring("--parentPid=".Length);
                    if (int.TryParse(s, out var pid))
                        _parentPid = pid;
                }
            }
        }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_allowClose)
            {
                e.Cancel = true;

                // Cancelar em silêncio fazia a janela parecer bloqueada, e o utilizador
                // ia ao gestor de tarefas - que é precisamente a pior altura para matar
                // o processo, porque pode estar a meio da instalação. Explicar porquê.
                //
                // Fecho pedido pelo Windows (encerrar sessão, desligar) não leva aviso:
                // não há lá ninguém para o ler.
                if (e.CloseReason == CloseReason.UserClosing)
                {
                    MessageBox.Show(
                        this,
                        "A actualização está a decorrer e não pode ser interrompida a meio.\n\n" +
                        "Aguarde que termine. Se falhar, a janela liberta-se sozinha e poderá " +
                        "fechá-la.",
                        "AYGEST ERP",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }

                return;
            }
            base.OnFormClosing(e);
        }
        private async void UpdaterForm_Shown(object sender, EventArgs e)
        {
            try
            {
                SetStatus("A preparar verificação...", 2);

                // 1) garantir que AYGEST está fechado
                await CloseParentProcessIfAny();
                KillByNameIfStillRunning("AYGEST ERP");

                // 2) ler versão local
                var local = GetLocalVersionAYGEST();
                SetStatus($"Versão instalada: {local}", 10);

                // 3) baixar version.json da release do canal (a «latest», salvo --canal)
                SetStatus("A verificar atualização...", 18);

                var versionUrl = DownloadBase + "version.json";
                var versionJson = await DownloadStringAsync(versionUrl);

                var info = JsonConvert.DeserializeObject<VersionInfo>(versionJson);
                if (info == null || string.IsNullOrWhiteSpace(info.version))
                    throw new Exception("version.json inválido.");

                var remote = new Version(info.version);
                lbNovaVersao.Text ="Nova versão: "+ remote.ToString();
                SetStatus($"Versão disponível: {remote}", 25);

                // 4) Sem update
                if (remote <= local)
                {
                    SetStatus("Sem atualização. A iniciar AYGEST...", 100);

                    // Task.Delay e não Thread.Sleep: o Sleep corria na thread da interface
                    // e deixava a janela dez segundos sem responder - sem repintar e sem
                    // fechar. Era um dos casos em que só o gestor de tarefas a tirava do ecrã.
                    await Task.Delay(1500);

                    if (_restart) StartApp(updatedFlag: true);

                    FinishAndClose();
                    return;
                }

                // 5) Update obrigatório, ou uma correcção opcional que o utilizador mandou instalar no AYGEST (--autorizada)
                if (!info.mandatory && !VersaoAutorizada(remote))
                {
                    SetStatus("Atualização disponível (não obrigatória). A iniciar AYGEST...", 100);
                    if (_restart) StartApp(updatedFlag: true);

                    FinishAndClose();
                    return;
                }

                // 5b) Níveis de actualização: uma release funcional ou exclusiva só com a autorização do AYGEST, que confirmou
                //     a licença da empresa para ESTA versão (corrido à mão, ou com outra versão publicada entretanto, não instala).
                if (!info.ChegaATodos() && !VersaoAutorizada(remote))
                {
                    SetStatus("A versão " + remote + " não está incluída na licença. A iniciar AYGEST...", 100);
                    await Task.Delay(2500);

                    if (_restart) StartApp(updatedFlag: true);

                    FinishAndClose();
                    return;
                }

                // 6) Baixar instalador da mesma release
                var setupName = info.installerAssetName;
                if (string.IsNullOrWhiteSpace(setupName))
                    throw new Exception("installerAssetName vazio no version.json.");

                var setupUrl = DownloadBase + setupName;
                var setupPath = Path.Combine(WorkDir, setupName);

                // Limpa instalador antigo com mesmo nome (evita arquivo corrompido)
                SafeDelete(setupPath);

                SetStatus($"A baixar {setupName}...", 30);
                await DownloadFileWithProgressAsync(setupUrl, setupPath, 30, 80);

                // 7) Instalar silencioso (Inno)
                SetStatus("A aplicar atualização...", 85);
                var code = await RunInnoSilentAsync(setupPath);

                if (code != 0)
                    throw new Exception("Instalação falhou. Código: " + code);

                // 8) reiniciar app
                SetStatus("Atualizado com sucesso. A iniciar AYGEST...", 100);
                if (_restart) StartApp(updatedFlag: true);

                FinishAndClose();
            }
            catch (Exception ex)
            {
                Log("ERROR: " + ex);
                SetStatus("Falha na atualização: " + ex.Message, 100);

                // obrigatório: eu recomendo NÃO iniciar AYGEST aqui
                btnCloseAction.Enabled = true;
                _allowClose = true;
            }
        }
        private void FinishAndClose()
        {
            btnCloseAction.Enabled = true;
            _allowClose = true;
            Close();
        }
        private async Task CloseParentProcessIfAny()
        {
            if (!_parentPid.HasValue) return;

            try
            {
                var p = Process.GetProcessById(_parentPid.Value);
                if (p.HasExited) return;

                SetStatus("A fechar AYGEST...", 12);
                p.CloseMainWindow();

                await Task.Run(() => p.WaitForExit(6000));
                if (!p.HasExited)
                    p.Kill();
            }
            catch { }
        }
        private void KillByNameIfStillRunning(string name)
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    if (!p.HasExited) p.Kill();
                }
                catch { }
            }
        }
        private Version GetLocalVersionAYGEST()
        {
            var exe = Path.Combine(InstallDir, AppExeName);
            if (!File.Exists(exe)) return new Version(0, 0, 0, 0);

            var fvi = FileVersionInfo.GetVersionInfo(exe);
            if (Version.TryParse(fvi.FileVersion, out var v)) 
                return v;

            return new Version(0, 0, 0, 0);
        }
        /// <summary>True quando o AYGEST passou «--autorizada» com esta mesma versão.</summary>
        private bool VersaoAutorizada(Version remota)
        {
            Version autorizada;
            return !string.IsNullOrWhiteSpace(_versaoAutorizada)
                && Version.TryParse(_versaoAutorizada, out autorizada)
                && Normalizar(autorizada) == Normalizar(remota);
        }

        private static Version Normalizar(Version v)
        {
            return new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
        }

        private async Task<string> DownloadStringAsync(string url)
        {
            using (var http = CreateHttp())
            using (var resp = await http.GetAsync(url))
            {
                var body = await resp.Content.ReadAsStringAsync();

                if (!resp.IsSuccessStatusCode)
                    throw new Exception($"HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase})\nURL: {url}\n{body}");

                return body;
            }
        }
        private async Task DownloadFileWithProgressAsync(string url, string path, int startPercent, int endPercent)
        {
            using (var http = CreateHttp())
            using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
            {
                if (!resp.IsSuccessStatusCode)
                {
                    var body = await resp.Content.ReadAsStringAsync();
                    throw new Exception($"HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase})\nURL: {url}\n{body}");
                }

                var total = resp.Content.Headers.ContentLength ?? -1L;
                var canReport = total > 0;

                using (var input = await resp.Content.ReadAsStreamAsync())
                using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[81920];
                    long readTotal = 0;
                    int read;
                    var lastUi = Environment.TickCount;

                    while ((read = await input.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        await output.WriteAsync(buffer, 0, read);
                        readTotal += read;

                        if (canReport && Environment.TickCount - lastUi > 120)
                        {
                            lastUi = Environment.TickCount;
                            var raw = (double)readTotal / total;
                            var pct = startPercent + (int)Math.Round(raw * (endPercent - startPercent));
                            pct = Math.Max(startPercent, Math.Min(endPercent, pct));
                            SetProgress(pct);
                        }
                    }
                }
            }

            SetProgress(endPercent);
        }
        /// <summary>
        /// Corre o instalador do Inno em modo silencioso e espera pelo fim SEM bloquear a
        /// interface.
        ///
        /// A versão anterior fazia <c>p.WaitForExit()</c> directamente na thread da
        /// interface, o que deixava a janela congelada durante toda a instalação - podiam
        /// ser minutos, com a barra parada nos 85% e a janela a não responder nem ao
        /// botão de fechar. Era a principal razão para se recorrer ao gestor de tarefas.
        /// </summary>
        /// <param name="installerPath">Caminho do instalador transferido.</param>
        /// <returns>Código de saída do instalador; 1 se o processo não chegou a arrancar.</returns>
        private async Task<int> RunInnoSilentAsync(string installerPath)
        {
            var args =
                "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART " +
                "/DIR=\"C:\\AYF\\AYGEST\" " +
                "/LOG=\"C:\\AYF\\Updater\\work\\install.log\"";

            var psi = new ProcessStartInfo
            {
                FileName = installerPath,
                Arguments = args,
                UseShellExecute = true,
                WorkingDirectory = WorkDir
            };

            var p = Process.Start(psi);
            if (p == null) return 1;

            using (p)
            {
                await Task.Run(() => p.WaitForExit());
                return p.ExitCode;
            }
        }
        /// <summary>
        /// Relança o AYGEST ERP depois da actualização, <b>sem</b> os privilégios de
        /// administrador do Updater.
        ///
        /// Um processo-filho herda o token do pai, e o Updater passou a correr elevado
        /// (ver app.manifest). Deixar o AYGEST herdar essa elevação traria efeitos
        /// indesejados que ninguém associaria à actualização: as unidades de rede
        /// mapeadas deixam de ser visíveis para um processo elevado (um Z: usado para
        /// guardar relatórios desaparecia), o arrastar-e-largar do Explorador deixa de
        /// funcionar por UIPI, e os ficheiros criados passam a ficar com dono
        /// administrador.
        ///
        /// A saída é pedir ao Explorador que arranque a aplicação: ele corre com o token
        /// normal do utilizador e o AYGEST nasce sem elevação. O Explorador não
        /// encaminha argumentos, por isso o sinal "acabei de actualizar" vai por ficheiro
        /// (ver <see cref="FicheiroSinalActualizado"/>), que o AYGEST lê e apaga.
        /// </summary>
        /// <param name="updatedFlag">Se deve assinalar ao AYGEST que vem de uma actualização.</param>
        private void StartApp(bool updatedFlag)
        {
            var exe = Path.Combine(InstallDir, AppExeName);
            if (!File.Exists(exe)) return;

            if (updatedFlag)
            {
                try
                {
                    File.WriteAllText(FicheiroSinalActualizado, DateTime.Now.ToString("o"));
                }
                catch (Exception ex)
                {
                    // Sem o sinal o AYGEST apenas repete a verificação de versão, que não
                    // encontrará nada de novo. Não é motivo para não o abrir.
                    Log("Aviso: nao foi possivel escrever o sinal de actualizado: " + ex.Message);
                }
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + exe + "\"",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Log("Arranque pelo Explorador falhou (" + ex.Message + "); a arrancar directamente.");

                // Recurso: arranca herdando a elevação. Vale mais um AYGEST elevado do
                // que um utilizador sem aplicação nenhuma depois de actualizar.
                Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = updatedFlag ? "--updated" : "",
                    UseShellExecute = true
                });
            }
        }
        private HttpClient CreateHttp()
        {
            var http = new HttpClient();
            http.Timeout = TimeSpan.FromSeconds(25);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("AYGEST-Updater-Net48/1.0");
            return http;
        }
        private void SetStatus(string text, int pct)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => SetStatus(text, pct)));
                return;
            }

            lblStatus.Text = text;
            SetProgress(pct);
        }
        private void SetProgress(int pct)
        {
            if (pct < 0) pct = 0;
            if (pct > 100) pct = 100;

            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => SetProgress(pct)));
                return;
            }

            progressBar.Value = pct;

            // Se tiveres label de percent (opcional), ele não vai crashar
            var lbl = this.Controls.Find("lblPercent", true).FirstOrDefault() as Label;
            if (lbl != null) lbl.Text = pct + "%";
        }
        private void Log(string msg)
        {
            try
            {
                File.AppendAllText(Path.Combine(WorkDir, "updater.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + msg + Environment.NewLine);
            }
            catch { }
        }
        private void SafeDelete(string filePath)
        {
            try
            {
                if (File.Exists(filePath))
                    File.Delete(filePath);
            }
            catch { }
        }
        private void btnClose_Click(object sender, EventArgs e)
        {
            _allowClose = true;
            Close();
        }
    }
}
