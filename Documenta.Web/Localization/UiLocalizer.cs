namespace Documenta.Web.Localization;

public interface IUiLocalizer
{
    string Language { get; }
    string ShortCode { get; }
    event Action? Changed;

    void SetLanguage(string language);
    void ToggleLanguage();
    string T(string key);
}

public sealed class UiLocalizer : IUiLocalizer
{
    private static readonly Dictionary<string, (string En, string Es, string PtBr)> Strings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["nav.hub"] = ("GatePass Hub", "Panel GatePass", "Painel GatePass"),
        ["nav.scanner"] = ("Gate Scanner", "Escáner de Acceso", "Leitor de Portaria"),
        ["nav.wallet"] = ("Contractor Wallet", "Billetera Contratista", "Carteira Terceirizado"),
        ["nav.profiles"] = ("Risk Profiles", "Perfiles de Riesgo", "Perfis de Risco"),
        ["nav.contractors"] = ("Contractors & Waivers", "Contratistas y Permisos", "Contratadas e Exceções"),
        ["nav.users"] = ("Users & Invites", "Usuarios e Invitaciones", "Usuários e Convites"),
        ["nav.ai"] = ("AI Providers (BYOAI)", "Proveedores IA (BYOAI)", "Provedores IA (BYOAI)"),
        ["nav.reviews"] = ("Review Inbox", "Bandeja de Revisión", "Fila de Aprovação"),
        ["nav.gatelogs"] = ("Gate Logs & Muster", "Registros y Presencia", "Logs e Presença em Planta"),
        ["nav.policies"] = ("Host Policies", "Políticas de Seguridad", "Políticas de Segurança"),
        ["nav.events"] = ("Event Stream", "Flujo de Eventos", "Fluxo de Eventos"),
        ["nav.health"] = ("System Health", "Estado del Sistema", "Saúde do Sistema"),
        ["gate.granted"] = ("ACCESS GRANTED", "ACCESO AUTORIZADO", "ACESSO LIBERADO"),
        ["gate.denied"] = ("ACCESS DENIED", "ACCESO DENEGADO", "ACESSO BLOQUEADO"),
        ["gate.entry"] = ("Entry", "Entrada", "Entrada"),
        ["gate.exit"] = ("Exit", "Salida", "Saída"),
        ["gate.online"] = ("Online", "En Línea", "Online"),
        ["gate.offline"] = ("Offline", "Sin Conexión", "Offline"),
        ["auth.signin"] = ("Sign In", "Iniciar Sesión", "Entrar"),
        ["auth.signout"] = ("Sign out", "Cerrar sesión", "Sair"),
        ["auth.switch"] = ("Switch", "Cambiar", "Trocar"),
        ["auth.sso"] = ("Sign In with Enterprise SSO (OIDC)", "Ingresar con SSO Corporativo (OIDC)", "Entrar com SSO Corporativo (OIDC)"),
        ["auth.guest"] = ("Guest Viewer", "Visitante", "Visitante"),
        ["auth.readonly"] = ("Read-only", "Solo lectura", "Somente leitura"),
        ["latam.packs.title"] = ("LATAM Statutory Compliance Packs", "Paquetes Normativos LATAM", "Pacotes Normativos LATAM"),
        ["latam.packs.subtitle"] = (
            "1-click statutory profiles for Southern Cone beachhead (Argentina & Chile) and Pan-LATAM markets.",
            "Perfiles legales en 1 clic para Cono Sur (Argentina y Chile) y toda Latinoamérica.",
            "Perfis legais em 1 clique para Cone Sul (Argentina e Chile) e toda a América Latina."),
        ["latam.packs.provision"] = ("Load Country Pack", "Cargar Paquete País", "Carregar Pacote País"),
        ["latam.packs.beachhead"] = ("Wave 1 Beachhead", "Ola 1 Prioritaria", "Onda 1 Prioritária"),
        ["latam.period.monthly"] = ("Monthly Rolling", "Mensual Recurrente", "Mensal Recorrente"),
        ["latam.period.annual"] = ("Fixed / Annual", "Fijo / Anual", "Fixo / Anual"),
        ["latam.period.onetime"] = ("One-Time", "Única Vez", "Única Vez"),
        ["latam.payment.cleared"] = ("PAYMENT CLEARED", "PAGO LIBERADO", "PAGAMENTO LIBERADO"),
        ["latam.payment.hold"] = ("PAYMENT HOLD", "PAGO RETENIDO", "PAGAMENTO RETIDO"),
        ["profiles.title"] = ("Compliance Risk Profiles", "Perfiles de Riesgo y Cumplimiento", "Perfis de Risco e Conformidade")
    };

    public string Language { get; private set; } = "en";

    public string ShortCode => Language switch
    {
        "es" => "ES",
        "pt-BR" => "PT",
        _ => "EN"
    };

    public event Action? Changed;

    public void SetLanguage(string language)
    {
        var norm = NormalizeLanguage(language);
        if (string.Equals(Language, norm, StringComparison.Ordinal))
        {
            return;
        }

        Language = norm;
        Changed?.Invoke();
    }

    public void ToggleLanguage()
    {
        var next = Language switch
        {
            "en" => "es",
            "es" => "pt-BR",
            _ => "en"
        };
        SetLanguage(next);
    }

    public string T(string key)
    {
        if (Strings.TryGetValue(key, out var entry))
        {
            return Language switch
            {
                "es" => entry.Es,
                "pt-BR" => entry.PtBr,
                _ => entry.En
            };
        }

        return key;
    }

    private static string NormalizeLanguage(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "en";
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith("es", StringComparison.OrdinalIgnoreCase))
        {
            return "es";
        }

        if (trimmed.StartsWith("pt", StringComparison.OrdinalIgnoreCase))
        {
            return "pt-BR";
        }

        return "en";
    }
}
