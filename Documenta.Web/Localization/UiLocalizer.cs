namespace Documenta.Web.Localization;

public interface IUiLocalizer
{
    string Language { get; }
    event Action? Changed;

    void SetLanguage(string language);
    void ToggleLanguage();
    string T(string key);
}

public sealed class UiLocalizer : IUiLocalizer
{
    private static readonly Dictionary<string, (string En, string Es)> Strings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["nav.hub"] = ("GatePass Hub", "Panel GatePass"),
        ["nav.scanner"] = ("Gate Scanner", "Escáner de Acceso"),
        ["nav.wallet"] = ("Contractor Wallet", "Billetera Contratista"),
        ["nav.profiles"] = ("Risk Profiles", "Perfiles de Riesgo"),
        ["nav.contractors"] = ("Contractors & Waivers", "Contratistas y Permisos"),
        ["nav.users"] = ("Users & Invites", "Usuarios e Invitaciones"),
        ["nav.ai"] = ("AI Providers (BYOAI)", "Proveedores IA (BYOAI)"),
        ["nav.reviews"] = ("Review Inbox", "Bandeja de Revisión"),
        ["nav.gatelogs"] = ("Gate Logs & Muster", "Registros y Presencia"),
        ["nav.policies"] = ("Host Policies", "Políticas de Seguridad"),
        ["nav.events"] = ("Event Stream", "Flujo de Eventos"),
        ["nav.health"] = ("System Health", "Estado del Sistema"),
        ["gate.granted"] = ("ACCESS GRANTED", "ACCESO AUTORIZADO"),
        ["gate.denied"] = ("ACCESS DENIED", "ACCESO DENEGADO"),
        ["gate.entry"] = ("Entry", "Entrada"),
        ["gate.exit"] = ("Exit", "Salida"),
        ["gate.online"] = ("Online", "En Línea"),
        ["gate.offline"] = ("Offline", "Sin Conexión"),
        ["auth.signin"] = ("Sign In", "Iniciar Sesión"),
        ["auth.signout"] = ("Sign out", "Cerrar sesión"),
        ["auth.switch"] = ("Switch", "Cambiar"),
        ["auth.sso"] = ("Sign In with Enterprise SSO (OIDC)", "Ingresar con SSO Corporativo (OIDC)")
    };

    public string Language { get; private set; } = "en";
    public event Action? Changed;

    public void SetLanguage(string language)
    {
        var norm = string.Equals(language?.Trim(), "es", StringComparison.OrdinalIgnoreCase) ? "es" : "en";
        if (string.Equals(Language, norm, StringComparison.Ordinal))
        {
            return;
        }

        Language = norm;
        Changed?.Invoke();
    }

    public void ToggleLanguage() => SetLanguage(Language == "en" ? "es" : "en");

    public string T(string key)
    {
        if (Strings.TryGetValue(key, out var pair))
        {
            return Language == "es" ? pair.Es : pair.En;
        }

        return key;
    }
}
