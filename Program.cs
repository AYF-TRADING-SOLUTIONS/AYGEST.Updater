using System;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace AYGEST.Updater
{
    static class Program
    {
        /// <summary>
        /// Nome do exclusor que garante uma só instância do Updater na máquina.
        ///
        /// O prefixo <c>Global\</c> é obrigatório: o Updater arranca elevado (ver
        /// app.manifest) e uma instância antiga pode ter ficado a correr sem elevação
        /// ou noutra sessão de terminal. Um exclusor local (<c>Local\</c>) não seria
        /// visto entre as duas e a guarda não serviria de nada.
        /// </summary>
        private const string NomeExclusorInstancia = @"Global\AYGEST_UPDATER_INSTANCIA_UNICA";

        [STAThread]
        static void Main(string[] args)
        {
            // GitHub precisa TLS 1.2 na maior parte dos Windows
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;

            // Duas instâncias em simultâneo eram a causa do erro "O processo não pode
            // acessar o arquivo 'C:\AYF\Updater\work\...'": a primeira mantinha o
            // instalador aberto em FileShare.None e a segunda não o conseguia
            // reescrever. A segunda instância avisa e sai - nunca fica a competir.
            Mutex exclusor = null;
            bool primeiraInstancia = true;

            try
            {
                exclusor = new Mutex(true, NomeExclusorInstancia, out primeiraInstancia);
            }
            catch (UnauthorizedAccessException)
            {
                // O exclusor existe mas pertence a um contexto que não podemos abrir.
                // Assumir que já há uma instância a correr é a leitura segura: mais vale
                // pedir ao utilizador que feche a anterior do que competir pelo ficheiro.
                primeiraInstancia = false;
            }
            catch (Exception)
            {
                // Qualquer outra falha na criação do exclusor não pode impedir a
                // actualização de acontecer - segue-se em frente sem a guarda.
                primeiraInstancia = true;
            }

            try
            {
                if (!primeiraInstancia)
                {
                    MessageBox.Show(
                        "A actualização do AYGEST já está a decorrer noutra janela.\n\n" +
                        "Aguarde que termine. Se a janela anterior não responder, feche-a " +
                        "antes de tentar de novo.",
                        "AYGEST ERP",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                Application.Run(new UpdaterForm(args));
            }
            finally
            {
                if (exclusor != null)
                {
                    // Só liberta quem chegou a ficar dono. Chamar ReleaseMutex sem posse
                    // lança ApplicationException.
                    if (primeiraInstancia)
                    {
                        try { exclusor.ReleaseMutex(); } catch { }
                    }

                    exclusor.Dispose();
                }
            }
        }
    }
}
