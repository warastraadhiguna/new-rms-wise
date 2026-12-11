using Pos.NodeService.Devices;
using Pos.Shared.Devices;

namespace Pos.NodeService.Api;

/// <summary>
/// Every /api/v1 request must carry the device credential (header <c>X-Device-Credential</c>: "&lt;device id&gt;.&lt;secret&gt;",
/// issued once after HQ approved the device's activation request). The plain <c>X-Device-Id</c> of before is not
/// accepted. Exempt: asking for activation and checking it (the PC has no credential yet). A device HQ revoked is
/// refused as soon as the revocation was pulled (403 device_revoked). The credential is bound to the PC: header
/// <c>X-Device-Fingerprint</c> must equal the fingerprint of the activation request (403 device_mismatch). The device id is then available through
/// <see cref="DeviceId"/>.
/// </summary>
public sealed class DeviceFilter(DeviceActivationService devices) : IEndpointFilter
{
    public const string Header = DeviceActivationRules.CredentialHeader;
    private const string ItemKey = "pos.device_id";

    public static Guid DeviceId(HttpContext context) =>
        context.Items[ItemKey] as Guid? ?? throw new InvalidOperationException("DeviceFilter did not run for this endpoint.");

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var (result, deviceId) = await devices.VerifyAsync(
            http.Request.Headers[Header].ToString(), http.Request.Headers[DeviceActivationRules.FingerprintHeader].ToString(), http.RequestAborted);
        switch (result)
        {
            case DeviceCheck.Ok:
                http.Items[ItemKey] = deviceId;
                return await next(context);
            case DeviceCheck.Missing:
                throw new ApiException(StatusCodes.Status401Unauthorized, "device_not_activated",
                    "Perangkat ini belum diaktivasi. Buka aplikasi kasir di PC ini untuk meminta aktivasi ke pusat.");
            case DeviceCheck.Revoked:
                throw new ApiException(StatusCodes.Status403Forbidden, "device_revoked",
                    "Perangkat ini sudah dicabut oleh pusat dan tidak bisa dipakai lagi. Hubungi admin pusat untuk aktivasi ulang.");
            case DeviceCheck.Mismatch:
                throw new ApiException(StatusCodes.Status403Forbidden, "device_mismatch",
                    "Kredensial perangkat tidak cocok dengan komputer ini. Aktivasi ulang perangkat ini.");
            case DeviceCheck.NotActive:
                throw new ApiException(StatusCodes.Status403Forbidden, "device_not_active", "Perangkat ini tidak aktif. Hubungi admin pusat.");
            default:
                throw new ApiException(StatusCodes.Status401Unauthorized, "device_invalid",
                    "Kredensial perangkat tidak dikenal node ini. Aktivasi ulang perangkat ini.");
        }
    }
}
