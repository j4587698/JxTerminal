using System;
using System.Text.Json.Serialization;
using JxTerminal.Services;
using TinyDb.Attributes;

namespace JxTerminal.Models;

public enum KeyType
{
    RSA2048,
    RSA4096,
    ED25519,
    ECDSA
}

[Entity("keys")]
public class KeyItem
{
    [Id]
    public Guid Id { get; set; } = Guid.NewGuid();

    private string _name = string.Empty;
    public string Name
    {
        get => string.IsNullOrEmpty(_name) ? LocalizationService.Instance["NewKey"] : _name;
        set => _name = value;
    }

    public KeyType Type { get; set; } = KeyType.ED25519;

    [JsonIgnore]
    [BsonIgnore]
    public string PrivateKeyPem { get; set; } = string.Empty;

    public string EncryptedPrivateKey
    {
        get => SecurityService.Encrypt(PrivateKeyPem);
        set => PrivateKeyPem = SecurityService.Decrypt(value);
    }

    public string PublicKeyOpenSsh { get; set; } = string.Empty;

    public string Fingerprint { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public string Notes { get; set; } = string.Empty;

    [JsonIgnore]
    public string DisplayType => Type switch
    {
        KeyType.RSA2048 => "RSA 2048",
        KeyType.RSA4096 => "RSA 4096",
        KeyType.ED25519 => "ED25519",
        KeyType.ECDSA => "ECDSA 256",
        _ => "Unknown"
    };
}
