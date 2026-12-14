using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Match3.Engine.Runtime.LiveOps;
using NUnit.Framework;

namespace Match3.Engine.Tests.Editor
{
    // ENG-M20-009 ES256 interop evidence: every vector in EcdsaP256InteropVectors was produced and re-verified by .NET's
    // platform ECDsa (Tools/EcdsaP256VectorGen), an implementation independent of the engine's managed EcdsaP256.
    // Hand-built negative vectors below cover the scalar range, encoding and point-validation rules.
    public sealed class EcdsaP256InteropTests
    {
        private static readonly BigInteger N = BigInteger.Parse(
            "0ffffffff00000000ffffffffffffffffbce6faada7179e84f3b9cac2fc632551", NumberStyles.HexNumber);
        private static readonly BigInteger P = BigInteger.Parse(
            "0ffffffff00000001000000000000000000000000ffffffffffffffffffffffff", NumberStyles.HexNumber);

        private static IEnumerable<EcdsaP256InteropVectors.Vector> Valid() => EcdsaP256InteropVectors.Valid;

        internal static byte[] FromHex(string hex)
        {
            var b = new byte[hex.Length / 2];
            for (var i = 0; i < b.Length; i++) b[i] = Convert.ToByte(hex.Substring(2 * i, 2), 16);
            return b;
        }

        internal static byte[] Be32(BigInteger v)
        {
            var le = v.ToByteArray();
            var be = new byte[32];
            for (var i = 0; i < 32 && i < le.Length; i++) be[31 - i] = le[i];
            return be;
        }

        private static BigInteger Scalar(byte[] sig, int offset) =>
            new BigInteger(sig.Skip(offset).Take(32).Reverse().Concat(new byte[] { 0 }).ToArray());

        private static byte[] Sig(BigInteger r, BigInteger s) => Be32(r).Concat(Be32(s)).ToArray();

        [TestCaseSource(nameof(Valid))]
        public void DotNetGeneratedVector_Verifies(EcdsaP256InteropVectors.Vector v)
        {
            var pk = FromHex(v.PublicKeyHex);
            var sig = FromHex(v.SignatureHex);
            Assert.IsTrue(EcdsaP256.IsValidPublicKey(pk));
            Assert.AreEqual(EcdsaP256.SignatureLength, sig.Length);
            Assert.AreEqual(v.HighS, Scalar(sig, 32) > N / 2, "fixture S classification");
            Assert.IsTrue(EcdsaP256.Verify(pk, FromHex(v.MessageHex), sig));
        }

        [Test]
        public void Fixture_CoversLowAndHighS_SeveralKeysAndMessages()
        {
            var all = EcdsaP256InteropVectors.Valid;
            Assert.GreaterOrEqual(all.Length, 20);
            Assert.GreaterOrEqual(all.Count(v => v.HighS), 10);
            Assert.GreaterOrEqual(all.Count(v => !v.HighS), 10);
            Assert.GreaterOrEqual(all.Select(v => v.PublicKeyHex).Distinct().Count(), 4);
            Assert.GreaterOrEqual(all.Select(v => v.MessageHex).Distinct().Count(), 8);
            Assert.IsTrue(all.Any(v => v.MessageHex.Length == 0), "empty message");
        }

        [TestCaseSource(nameof(Valid))]
        public void MalleatedCounterpart_AlsoVerifies_HighSIsAccepted(EcdsaP256InteropVectors.Vector v)
        {
            // Documents the accepted malleability: (r, n - s) is valid too, so signature bytes are not an identity.
            var sig = FromHex(v.SignatureHex);
            var flipped = Sig(Scalar(sig, 0), N - Scalar(sig, 32));
            Assert.IsTrue(EcdsaP256.Verify(FromHex(v.PublicKeyHex), FromHex(v.MessageHex), flipped));
        }

        private static IEnumerable<TestCaseData> Negative()
        {
            foreach (var v in new[] { EcdsaP256InteropVectors.Valid.First(x => !x.HighS), EcdsaP256InteropVectors.Valid.First(x => x.HighS) })
            {
                var tag = v.HighS ? "highS " : "lowS ";
                var pk = FromHex(v.PublicKeyHex);
                var msg = FromHex(v.MessageHex);
                var sig = FromHex(v.SignatureHex);
                var r = Scalar(sig, 0);
                var s = Scalar(sig, 32);
                var max = (BigInteger.One << 256) - 1;
                TestCaseData Case(string name, byte[] k, byte[] m, byte[] g) => new TestCaseData(k, m, g).SetName(tag + name);

                yield return Case("r = 0", pk, msg, Sig(0, s));
                yield return Case("s = 0", pk, msg, Sig(r, 0));
                yield return Case("r = s = 0", pk, msg, new byte[64]);
                yield return Case("r = n", pk, msg, Sig(N, s));
                yield return Case("s = n", pk, msg, Sig(r, N));
                yield return Case("r = n + 1", pk, msg, Sig(N + 1, s));
                yield return Case("s = n + 1", pk, msg, Sig(r, N + 1));
                yield return Case("r = 2^256 - 1", pk, msg, Sig(max, s));
                yield return Case("s = 2^256 - 1", pk, msg, Sig(r, max));
                if (r + N <= max) yield return Case("r + n (same residue, out of range)", pk, msg, Sig(r + N, s));
                if (s + N <= max) yield return Case("s + n (same residue, out of range)", pk, msg, Sig(r, s + N));
                yield return Case("signature 63 bytes", pk, msg, sig.Take(63).ToArray());
                yield return Case("signature 65 bytes", pk, msg, sig.Concat(new byte[] { 0 }).ToArray());
                yield return Case("signature empty", pk, msg, new byte[0]);
                yield return Case("signature DER-shaped 72 bytes", pk, msg,
                    new byte[] { 0x30, 0x46, 0x02, 0x21, 0x00 }.Concat(sig.Take(32)).Concat(new byte[] { 0x02, 0x21, 0x00 }).Concat(sig.Skip(32)).ToArray());
                yield return Case("swapped r/s", pk, msg, sig.Skip(32).Concat(sig.Take(32)).ToArray());
                yield return Case("flipped message bit (first byte)", pk, Flip(msg, 0), sig);
                yield return Case("flipped message bit (last byte)", pk, Flip(msg, Math.Max(0, msg.Length - 1)), sig);
                yield return Case("flipped signature bit in r", pk, msg, Flip(sig, 5));
                yield return Case("flipped signature bit in s", pk, msg, Flip(sig, 40));

                var offCurve = (byte[])pk.Clone();
                offCurve[64] ^= 1;
                yield return Case("public key off curve", offCurve, msg, sig);
                var xIsP = (byte[])pk.Clone();
                Array.Copy(Be32(P), 0, xIsP, 1, 32);
                yield return Case("public key x = p", xIsP, msg, sig);
                // x + p keeps the same residue but is not a valid encoding (only possible while x + p < 2^256).
                var x = new BigInteger(pk.Skip(1).Take(32).Reverse().Concat(new byte[] { 0 }).ToArray());
                if (x + P <= max)
                {
                    var xPlusP = (byte[])pk.Clone();
                    Array.Copy(Be32(x + P), 0, xPlusP, 1, 32);
                    yield return Case("public key x + p (>= p)", xPlusP, msg, sig);
                }
                var yIsP = (byte[])pk.Clone();
                Array.Copy(Be32(P), 0, yIsP, 33, 32);
                yield return Case("public key y = p", yIsP, msg, sig);
                foreach (byte prefix in new byte[] { 0x02, 0x03 })
                {
                    yield return Case("compressed 33-byte key 0x0" + prefix, new[] { prefix }.Concat(pk.Skip(1).Take(32)).ToArray(), msg, sig);
                    var relabeled = (byte[])pk.Clone();
                    relabeled[0] = prefix;
                    yield return Case("65-byte key with prefix 0x0" + prefix, relabeled, msg, sig);
                }
                var hybrid = (byte[])pk.Clone();
                hybrid[0] = 0x06;
                yield return Case("hybrid prefix 0x06", hybrid, msg, sig);
                yield return Case("raw 64-byte key without prefix", pk.Skip(1).ToArray(), msg, sig);
                yield return Case("all-zero key", new byte[65], msg, sig);
                var other = EcdsaP256InteropVectors.Valid.First(o => o.PublicKeyHex != v.PublicKeyHex);
                yield return Case("other generated key", FromHex(other.PublicKeyHex), msg, sig);
                yield return Case("null key", null, msg, sig);
                yield return Case("null message", pk, null, sig);
                yield return Case("null signature", pk, msg, null);
            }
        }

        private static byte[] Flip(byte[] b, int index)
        {
            if (b.Length == 0) return new byte[] { 1 };
            var c = (byte[])b.Clone();
            c[index] ^= 0x01;
            return c;
        }

        [TestCaseSource(nameof(Negative))]
        public void HandBuiltNegativeVector_IsRejected(byte[] publicKey, byte[] message, byte[] signature)
        {
            Assert.IsFalse(EcdsaP256.Verify(publicKey, message, signature));
        }

        [Test]
        public void PublicKey_CoordinateAtOrAboveP_IsRejectedEvenWhenItsResidueIsOnTheCurve()
        {
            // Find a genuine curve point with a small x (x < 2^256 - p), so x + p still fits in 32 bytes and encodes the
            // same residue. p = 3 (mod 4), so sqrt(a) = a^((p + 1) / 4) when a is a quadratic residue.
            var b = BigInteger.Parse("05ac635d8aa3a93e7b3ebbd55769886bc651d06b0cc53b0f63bce3c3e27d2604b", NumberStyles.HexNumber);
            BigInteger Mod(BigInteger v) => (v % P + P) % P;
            for (BigInteger x = 0; x < 1000; x++)
            {
                var rhs = Mod(x * x * x - 3 * x + b);
                var y = BigInteger.ModPow(rhs, (P + 1) / 4, P);
                if (Mod(y * y) != rhs) continue;
                byte[] Point(BigInteger px, BigInteger py) => new byte[] { 4 }.Concat(Be32(px)).Concat(Be32(py)).ToArray();
                Assert.IsTrue(EcdsaP256.IsValidPublicKey(Point(x, y)), "canonical encoding of the point is valid");
                Assert.IsFalse(EcdsaP256.IsValidPublicKey(Point(x + P, y)), "x + p: same residue, non-canonical");
                // Either root works; use the smaller one so that y + p also fits in 32 bytes when possible.
                var yLow = BigInteger.Min(y, P - y);
                if (yLow + P < BigInteger.One << 256)
                    Assert.IsFalse(EcdsaP256.IsValidPublicKey(Point(x, yLow + P)), "y + p: same residue, non-canonical");
                return;
            }
            Assert.Fail("no small-x curve point found");
        }

        [Test]
        public void Verify_FailsClosedOnUnexpectedException()
        {
            var v = EcdsaP256InteropVectors.Valid[0];
            var pk = FromHex(v.PublicKeyHex);
            var msg = FromHex(v.MessageHex);
            var sig = FromHex(v.SignatureHex);
            Assert.IsTrue(EcdsaP256.Verify(pk, msg, sig));
            foreach (var ex in new Exception[] { new InvalidOperationException(), new OverflowException(), new IndexOutOfRangeException(),
                         new NotSupportedException(), new DivideByZeroException() })
            {
                LiveOpsFaultInjection.Hook = point => { if (point == "EcdsaP256.Verify") throw ex; };
                try
                {
                    Assert.IsFalse(EcdsaP256.Verify(pk, msg, sig), ex.GetType().Name);
                }
                finally
                {
                    LiveOpsFaultInjection.Hook = null;
                }
            }
            Assert.IsTrue(EcdsaP256.Verify(pk, msg, sig), "hook removed");
        }
    }
}
