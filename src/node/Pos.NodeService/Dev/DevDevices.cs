using Dapper;
using MySqlConnector;
using Pos.NodeService.Data;
using Pos.NodeService.Nodes;
using Pos.Shared.Devices;

namespace Pos.NodeService.Dev;

/// <summary>
/// Development only (the caller refuses databases not named *_dev): an ACTIVE device with an issued credential, as if
/// HQ had approved an activation request. Production devices exist only through HQ's approval.
/// </summary>
public static class DevDevices
{
    /// <summary>
    /// The predictable secret of a DEVELOPMENT device (dev seed, tests): derived from its id, so a dev desktop or a test
    /// can compute the credential. Never used for devices HQ approved (those get a random secret).
    /// </summary>
    public static string DevSecret(Guid deviceId) => DeviceActivationRules.Hash("pos-dev-device:" + deviceId.ToString("D"));

    public static string DevCredential(Guid deviceId) => DeviceActivationRules.Credential(deviceId, DevSecret(deviceId));

    /// <summary>The predictable machine fingerprint of a DEVELOPMENT device in tests (the dev seed uses this PC's).</summary>
    public static string DevFingerprint(Guid deviceId) => DeviceActivationRules.Hash("pos-dev-machine:" + deviceId.ToString("D"));

    /// <summary>
    /// Gives an existing (dev) device an activation request and an issued credential with <see cref="DevSecret"/>, bound to
    /// <paramref name="fingerprint"/> (default <see cref="DevFingerprint"/>).
    /// </summary>
    public static async Task IssueDevCredentialAsync(
        MySqlConnection c, MySqlTransaction? tx, Guid deviceId, CancellationToken ct = default, string? fingerprint = null)
    {
        var activationId = Guid.CreateVersion7();
        await c.ExecuteAsync(new CommandDefinition(
            """
            UPDATE devices SET fingerprint = @fingerprint WHERE id = @deviceId;
            INSERT INTO device_activations (id, node_id, name, type, fingerprint, machine_name, requested_at)
            SELECT @activationId, node_id, name, type, fingerprint, 'dev', UTC_TIMESTAMP(3) FROM devices WHERE id = @deviceId;
            UPDATE devices SET activation_id = @activationId WHERE id = @deviceId;
            INSERT INTO device_credentials (activation_id, claim_hash, device_id, secret_hash, issued_at)
            VALUES (@activationId, @claim, @deviceId, @hash, UTC_TIMESTAMP(3));
            """,
            new
            {
                activationId, deviceId, claim = DeviceActivationRules.Hash(DeviceActivationRules.NewSecret()), hash = DeviceActivationRules.Hash(DevSecret(deviceId)),
                fingerprint = fingerprint ?? DevFingerprint(deviceId),
            },
            tx, cancellationToken: ct));
    }

    /// <returns>The credential "&lt;device id&gt;.&lt;secret&gt;".</returns>
    public static async Task<string> AddAsync(DbConnectionFactory connections, NodeInfo node, string name, CancellationToken ct = default)
    {
        var deviceId = Guid.CreateVersion7();
        var activationId = Guid.CreateVersion7();
        var secret = DeviceActivationRules.NewSecret();
        var fingerprint = DeviceActivationRules.CurrentMachineFingerprint();      // dev: the desktop runs on this PC
        await using var c = await connections.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await c.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO device_activations (id, node_id, name, type, fingerprint, machine_name, requested_at)
            VALUES (@activationId, @nodeId, @name, 'CASHIER_PC', @fingerprint, 'add-device', UTC_TIMESTAMP(3));
            INSERT INTO devices (id, node_id, activation_id, name, type, fingerprint, public_key, status, approved_at)
            VALUES (@deviceId, @nodeId, @activationId, @name, 'CASHIER_PC', @fingerprint, '', 'ACTIVE', UTC_TIMESTAMP(3));
            INSERT INTO device_credentials (activation_id, claim_hash, device_id, secret_hash, issued_at)
            VALUES (@activationId, @claim, @deviceId, @hash, UTC_TIMESTAMP(3));
            """,
            new
            {
                activationId, deviceId, nodeId = node.Id, name, fingerprint, claim = DeviceActivationRules.Hash(DeviceActivationRules.NewSecret()),
                hash = DeviceActivationRules.Hash(secret),
            }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return DeviceActivationRules.Credential(deviceId, secret);
    }
}
