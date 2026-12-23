namespace AYGEST.Updater
{
    public class VersionInfo
    {
        public string version { get; set; }
        public bool mandatory { get; set; }
        public string installerAssetName { get; set; }

        /// <summary>Tipo da release (geral, correctiva, funcional, exclusiva); null nas anteriores a 07/12/2026 (= geral).</summary>
        public string tipo { get; set; }

        /// <summary>Nível mínimo da licença (1..3), opcional, por cima do do tipo.</summary>
        public int? nivelMinimo { get; set; }

        /// <summary>
        /// Só as gerais e as correctivas chegam a todos sem pedir licença (a mesma regra de
        /// AYGEST.Controllers.Actualizacao.ActualizacaoPermitidaRegras.NivelMinimoDaRelease, aqui sem a referência ao Controllers).
        /// </summary>
        public bool ChegaATodos()
        {
            if (nivelMinimo.HasValue && nivelMinimo.Value >= 1 && nivelMinimo.Value <= 3)
                return nivelMinimo.Value == 1;

            string t = (tipo ?? string.Empty).Trim().ToLowerInvariant();
            return t.Length == 0 || t == "geral" || t == "correctiva";
        }
    }

    public class GithubRelease
    {
        public string tag_name { get; set; }
        public GithubAsset[] assets { get; set; }
    }

    public class GithubAsset
    {
        public string name { get; set; }
        public string browser_download_url { get; set; }
        public long size { get; set; }
    }
}
