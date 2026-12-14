# ENG-M20-009 LiveOps config signing (ES256): contract and limits

Code: `Runtime/LiveOps/EcdsaP256.cs`, `Runtime/LiveOps/LiveOpsOperations.cs`.
Tests: `Tests/Editor/EcdsaP256InteropTests.cs`, `Tests/Editor/LiveOpsOperationsTests.cs`, `Tests/Editor/LiveOpsQaMatrixTests.cs`.
This document records engine behaviour and open policy items. It is not a production release approval: key custody, the
real signing service and the release policy are reserved for the owner and the backend.

## Algorithm and wire format

- ES256 = ECDSA over NIST P-256 with SHA-256. Public key = SEC1 uncompressed point (65 bytes, `0x04 || X || Y`).
  Signature = IEEE P1363 `r || s` (64 bytes), base64 in the record's `signature` field. These are the WebCrypto and
  .NET `DSASignatureFormat.IeeeP1363FixedFieldConcatenation` defaults. DER signatures are not accepted.
- `EcdsaP256.Verify` never throws. It rejects: `r` or `s` equal to 0 or `>= n`; wrong signature length; public keys
  that are not 65 bytes, that use a prefix other than `0x04` (compressed `0x02`/`0x03`, hybrid `0x06`), that have a
  coordinate `>= p`, or that are off the curve. It also returns false on any unexpected exception.
- Interop evidence: `Tests/Editor/EcdsaP256InteropVectors.cs` holds 20 signatures (10 low-S, 10 high-S, 8 messages,
  4 keys). They were produced and re-verified by .NET's platform `System.Security.Cryptography.ECDsa`, an
  implementation independent of the managed `EcdsaP256`, using `Tools/EcdsaP256VectorGen`. `EcdsaP256InteropTests`
  verifies all of them and runs the hand-built negative vectors listed above. No external test data (for example
  Wycheproof) was downloaded; doing so needs owner approval.

## `Sign` is test-only

`EcdsaP256.GenerateKey`, `Sign` and `SignWithNonce` are `internal` and exist for tests and offline tooling:

- `Sign` uses a random nonce. It does **not** implement RFC 6979 deterministic nonces. (`SignWithNonce` only replays
  the RFC 6979 known answer in a test.)
- The arithmetic is variable-time `BigInteger` code. It is **not** constant-time and can leak timing information
  about the private scalar.

They must never back a production signer. Production signing happens in the backend's key custody, and private keys
never enter this repository. `ConfigReleasePipeline` only receives a signing callback per environment.

## High-S signatures are accepted; identity is the content digest

`Verify` accepts both low-S and high-S signatures, as WebCrypto and .NET do. As a result, `(r, s)` and `(r, n - s)`
are both valid for the same signed bytes: signatures are malleable.

- **Release identity is `ConfigReleaseRecord.ContentSha256`**: the SHA-256 of the signed bytes (the canonical record
  without `signature`), so it does not depend on the signature.
- `ConfigReleaseRecord.Sha256` and the release log's `recordSha256` hash the signature too. They identify one byte
  representation, not the release, so never use them as replay, dedup or cache keys. Replay protection is the
  strictly increasing `sequence` per game and environment, held in the persisted `ConfigClientState`. A malleated
  twin of an accepted record is rejected as `StaleSequence`; a test covers this.

## Per-environment key pinning

- Each pinned key is a `ConfigTrustedKey(keyId, environment, publicKey)` and verifies **only** records whose
  `environment` equals the key's environment. Any other record is rejected with `KeyEnvironmentMismatch` before the
  signature is checked. A dev or staging key therefore never validates a prod record, even if it signs one.
- `ConfigTrustedKeys` rejects a key set that pins the same public key for two environments, and rejects duplicate key
  ids. Revocation is by key id.
- `ConfigReleasePipeline` takes one `ConfigReleaseSigner(environment, keyId, sign)` per environment, with a distinct
  key id for each, plus the pinned `ConfigTrustedKeys` of the game build. Releasing to an environment without a signer
  fails with `NoSignerForEnvironment`. Before a record is appended to the release log, the signer's key id must be
  pinned, unrevoked and pinned for the target environment (`UnknownKey`, `RevokedKey`, `KeyEnvironmentMismatch`),
  and the signer's output must verify against that pinned public key (`SignerKeyMismatch`, e.g. a signer wired to
  another environment's key). Nothing is logged or released in either case.
- The record environment must also equal the client's environment (`WrongEnvironment`).

## Fail closed on unexpected exceptions

`ConfigBundle.TryParse`, `ConfigReleaseRecord.TryParse`, `ConfigClientState.TryParse`, `ConfigReleaseLog.TryImport`,
`EcdsaP256.Verify` / `IsValidPublicKey` and `ConfigBundleVerifier.TryAccept` catch every exception. They reject with
`MalformedBundle`, `MalformedSignatureBlock`, `MalformedLog`, `false` or `VerificationFault` respectively, and the
client keeps its last-known-good state. Tests inject unexpected exception types through the internal, thread-static
`LiveOpsFaultInjection` hook, which is null outside those tests.

## Backend requirement: canonical-JSON byte compatibility

The signature covers the UTF-8 bytes of `LiveOps.CanonicalJson.Serialize(record without "signature")`, and the bundle
digest is SHA-256 over the canonical bundle. A backend signer must emit **byte-identical** canonical JSON:

- object keys sorted by code point (keys are restricted to `[A-Za-z0-9_-]`, so ordinal order equals code-point order);
- no whitespace: separators `,` and `:`;
- integers only (no fractions or exponents), `true` / `false` / `null`;
- strings ASCII-only: `"` and `\` escaped; `\b \f \n \r \t` as short escapes; every other character outside
  0x20..0x7E (including DEL 0x7F, all non-ASCII, and astral characters as UTF-16 surrogate pairs) as `\uXXXX` with
  **lowercase** hex.

This matches Python `json.dumps(value, sort_keys=True, separators=(",", ":"), ensure_ascii=True)`. Plain JavaScript
`JSON.stringify` is **not** compatible: it does not sort keys, emits non-ASCII characters raw and does not escape DEL.
A Workers/Node signer needs a canonicalizer with these exact rules and should be checked against the engine's own
canonical output (for example a record produced by `ConfigReleasePipeline` in a test).

## Open finding: no maximum record age (freeze attack). Owner/backend decision

The client rejects records issued in the future (`IssuedInFuture`, with `MaxClockSkew` = 5 minutes) and replays
(`sequence`), but it enforces **no maximum age**. An attacker who controls delivery can withhold newer releases and
serve an older, validly signed release that the client has not yet seen, or keep serving nothing new, to freeze the
client on stale config. The engine deliberately does **not** pick a cutoff, because the right value depends on
backend policy, offline play expectations and how often releases happen. Options for the owner/backend to decide:

- a maximum record age relative to the trusted server anchor, with a fallback to the last-known-good config when it
  is exceeded;
- a signed, short-lived "latest sequence" or timestamp statement (TUF-style) fetched alongside the config;
- an explicit expiry field in the signed record.

Until that decision is made, this finding stays open. It is not a reason to ship production keys.
