# EcdsaP256VectorGen (ENG-M20-009 interop evidence)

Offline .NET console tool that produces the static fixture
`Packages/com.match3.engine/Tests/Editor/EcdsaP256InteropVectors.cs`.

- Signer: the platform `System.Security.Cryptography.ECDsa` (NIST P-256, SHA-256, IEEE P1363 `r||s`), i.e. an
  independent implementation from the engine's managed `EcdsaP256`.
- Output: 20 vectors (10 low-S, 10 high-S, all produced natively by .NET, not by malleating S), over 8 messages
  (empty, one zero byte, ASCII, canonical-JSON-like text, non-ASCII UTF-8, 0x00..0xff, 64 x 0xff, 1000 bytes),
  using 4 throwaway keys. Each signature is re-verified by .NET before it is written; private keys are discarded.
- No network access and no downloaded test data (Wycheproof etc. would need owner approval).

Regenerate (from the repository root; needs a .NET 10 SDK; the project targets `net10.0`):

    dotnet run --project Tools/EcdsaP256VectorGen -- Packages/com.match3.engine/Tests/Editor/EcdsaP256InteropVectors.cs

`EcdsaP256InteropTests` verifies every vector with `EcdsaP256.Verify` and also runs hand-built negative vectors
(r or s = 0, = n, >= n, wrong lengths, off-curve point, x >= p, compressed 0x02/0x03 prefixes, flipped message bit,
swapped r/s). This directory is outside `Assets/` and `Packages/`, so Unity never imports or compiles it.
