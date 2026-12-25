namespace X1XPortalClient.Abstractions;

/// <summary>One CENC subsample: <see cref="ClearBytes"/> bytes in the clear,
/// followed by <see cref="EncryptedBytes"/> encrypted bytes.</summary>
public readonly record struct CencSubsample(int ClearBytes, int EncryptedBytes);

/// <summary>Thrown by a <see cref="IWidevineCdm"/> module when an operation
/// fails (unusable PSSH, rejected license, unknown key, malformed sample).</summary>
public sealed class WidevineCdmException : Exception
{
    public WidevineCdmException(string message) : base(message) { }
    public WidevineCdmException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// Contract implemented by the optional Widevine CDM module (the managed
/// assembly <c>widevine.dll</c>, loaded dynamically by
/// <see cref="WidevineCdmHost"/>). The module owns the CDM session and the
/// content keys — the host never sees them. The host drives the standard
/// three-step flow:
/// <code>
///   byte[] challenge = cdm.Challenge(psshBox);   // send to the license server
///   byte[]? next = cdm.Update(licenseResponse);  // keys loaded (loop while next != null)
///   byte[] clear = cdm.Decrypt(sample, kid, iv, subsamples);
/// </code>
/// Implementations must have a public parameterless constructor and may be
/// called from any thread (the host serializes calls per instance).
/// </summary>
public interface IWidevineCdm : IDisposable
{
    /// <summary>Builds the license challenge (license request) for a PSSH box.</summary>
    /// <param name="psshBox">The raw PSSH box (size + "pssh" type + body), as
    /// found in the DASH manifest's ContentProtection or the init segment.</param>
    /// <returns>The opaque challenge bytes to POST to the license server.</returns>
    /// <exception cref="WidevineCdmException">The CDM could not build a request.</exception>
    byte[] Challenge(ReadOnlySpan<byte> psshBox);

    /// <summary>Feeds the license server's response to the CDM and loads the
    /// content keys. Once this returns, <see cref="Decrypt"/> can decrypt
    /// samples for the KIDs covered by the license.</summary>
    /// <param name="licenseResponse">The raw license response body.</param>
    /// <returns>The next challenge when the CDM emits a follow-up session
    /// message (e.g. the license request that follows a certificate /
    /// individualization round), or <see langword="null"/> when no further
    /// round is pending. Callers should POST the returned challenge to the
    /// license server and call <see cref="Update"/> again until it returns
    /// null.</returns>
    /// <exception cref="WidevineCdmException">The license was rejected/invalid.</exception>
    byte[]? Update(ReadOnlySpan<byte> licenseResponse);

    /// <summary>Decrypts one CENC sample.</summary>
    /// <param name="sample">The encrypted sample bytes (whole sample).</param>
    /// <param name="keyId">The 16-byte KID of the track (tenc default / MPD default_KID).</param>
    /// <param name="iv">The per-sample IV (8 or 16 bytes, as declared by tenc).</param>
    /// <param name="subsamples">The subsample map for this sample (clear/encrypted
    /// byte pairs); pass an empty span when the whole sample is encrypted.</param>
    /// <returns>The decrypted sample (same length as <paramref name="sample"/>).</returns>
    /// <exception cref="WidevineCdmException">No key for the KID or the sample is malformed.</exception>
    byte[] Decrypt(ReadOnlySpan<byte> sample, ReadOnlySpan<byte> keyId, ReadOnlySpan<byte> iv,
        ReadOnlySpan<CencSubsample> subsamples);
}
