using System.Buffers.Binary;
using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

using KScript.Auth;

namespace KScript.Tests;

/// <summary>
/// A passkey on a pretend device: it answers registration options with a COSE EC2 public key and "none"
/// attestation, then signs the authenticator data and the hash of clientDataJSON for each sign-in.
/// </summary>
internal sealed class SoftwareAuthenticator : IDisposable
{
    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string rp, origin;
    private uint counter;

    public SoftwareAuthenticator(string rp, string origin, bool synced = false)
    {
        this.rp = rp;
        this.origin = origin;
        Synced = synced;
    }

    public byte[] Id { get; } = RandomNumberGenerator.GetBytes(32);

    /// <summary>The user handle the server gave at registration, sent back with each sign-in.</summary>
    public string Handle { get; private set; }

    /// <summary>A backed-up passkey (the BE and BS flags), such as one in a password manager.</summary>
    public bool Synced { get; }

    public void Dispose() => key.Dispose();

    private static string B64(byte[] data) => AuthApp.Base64Url(data);

    private byte[] PublicKey()
    {
        ECPoint point = key.ExportParameters(false).Q;
        var cbor = new CborWriter();
        cbor.WriteStartMap(5);
        cbor.WriteInt32(1); cbor.WriteInt32(2);
        cbor.WriteInt32(3); cbor.WriteInt32(-7);
        cbor.WriteInt32(-1); cbor.WriteInt32(1);
        cbor.WriteInt32(-2); cbor.WriteByteString(point.X);
        cbor.WriteInt32(-3); cbor.WriteByteString(point.Y);
        cbor.WriteEndMap();
        return cbor.Encode();
    }

    private byte[] Client(JsonNode options, string type) => Encoding.UTF8.GetBytes(
        new JsonObject { ["type"] = type, ["challenge"] = options["challenge"].GetValue<string>(), ["origin"] = origin }.ToJsonString());

    // UP | UV, plus BE | BS for a synced passkey; AT at registration.
    private byte Flags(bool attested) => (byte)(0x05 | (Synced ? 0x18 : 0) | (attested ? 0x40 : 0));

    private byte[] AuthData(byte flags, uint count)
    {
        var data = new byte[37];
        SHA256.HashData(Encoding.UTF8.GetBytes(rp)).CopyTo(data, 0);
        data[32] = flags;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(33), count);
        return data;
    }

    private JsonObject Response(JsonObject response) => new()
    {
        ["id"] = B64(Id), ["rawId"] = B64(Id), ["type"] = "public-key", ["response"] = response, ["clientExtensionResults"] = new JsonObject(),
    };

    /// <summary>The credential JSON for registration options (as text, or as the server sent them).</summary>
    public string Register(string options) => Register(JsonNode.Parse(options));

    public string Register(JsonNode options)
    {
        Handle = (string)options["user"]["id"];
        var attestation = new CborWriter();
        attestation.WriteStartMap(3);
        attestation.WriteTextString("fmt"); attestation.WriteTextString("none");
        attestation.WriteTextString("attStmt"); attestation.WriteStartMap(0); attestation.WriteEndMap();
        attestation.WriteTextString("authData");
        attestation.WriteByteString([.. AuthData(Flags(attested: true), 0), .. new byte[16], 0, (byte)Id.Length, .. Id, .. PublicKey()]);
        attestation.WriteEndMap();
        return Response(new JsonObject
        {
            ["clientDataJSON"] = B64(Client(options, "webauthn.create")), ["attestationObject"] = B64(attestation.Encode()),
        }).ToJsonString();
    }

    /// <summary>The assertion JSON for sign-in options.</summary>
    public string SignIn(string options) => SignIn(JsonNode.Parse(options));

    public string SignIn(JsonNode options)
    {
        byte[] authData = AuthData(Flags(attested: false), ++counter);
        byte[] client = Client(options, "webauthn.get");
        byte[] signature = key.SignData([.. authData, .. SHA256.HashData(client)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return Response(new JsonObject
        {
            ["authenticatorData"] = B64(authData), ["clientDataJSON"] = B64(client), ["signature"] = B64(signature), ["userHandle"] = Handle,
        }).ToJsonString();
    }
}
