namespace Documenta.Web;

public sealed record StorageRuntimeInfo(string Mode, bool UsesMongo);
public sealed record TokenLoginRequest(string Username, string Password);
public sealed record RefreshTokenRequest(string RefreshToken);
