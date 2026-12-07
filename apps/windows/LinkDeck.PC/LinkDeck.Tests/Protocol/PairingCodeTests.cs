using System;
using FluentAssertions;
using LinkDeck.Core.Protocol;
using Xunit;

namespace LinkDeck.Tests.Protocol
{
    public class PairingCodeTests
    {
        private const string Fp1 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
        private const string Fp2 = "ca978112ca1bbdcafac231b39a23dc4da786eff8147c4e72b9807785afee48bb";
        private const string Fp3 = "4e07408562bedb8b60ce05c1decfe3ad16b72230967de01f640b7e4729b49fce";

        [Fact]
        public void PairingCode_IsSixDigits()
        {
            var code = PairingManager.ComputePairingCode(Fp1, Fp2);
            code.Length.Should().Be(6);
            int.TryParse(code, out _).Should().BeTrue();
        }

        [Fact]
        public void PairingCode_OrderIndependent_IsCommutative()
        {
            var codeA = PairingManager.ComputePairingCode(Fp1, Fp2);
            var codeB = PairingManager.ComputePairingCode(Fp2, Fp1);
            codeA.Should().Be(codeB);
        }

        [Fact]
        public void PairingCode_IsDeterministic()
        {
            var code1 = PairingManager.ComputePairingCode(Fp1, Fp2);
            var code2 = PairingManager.ComputePairingCode(Fp1, Fp2);
            code1.Should().Be(code2);
        }

        [Fact]
        public void PairingCode_DifferentInputs_ProduceDifferentCodes()
        {
            var codeA = PairingManager.ComputePairingCode(Fp1, Fp2);
            var codeB = PairingManager.ComputePairingCode(Fp1, Fp3);
            codeA.Should().NotBe(codeB);
        }

        [Fact]
        public void PairingCode_CaseInsensitive()
        {
            var codeLower = PairingManager.ComputePairingCode(Fp1.ToLowerInvariant(), Fp2.ToLowerInvariant());
            var codeUpper = PairingManager.ComputePairingCode(Fp1.ToUpperInvariant(), Fp2.ToUpperInvariant());
            codeLower.Should().Be(codeUpper);
        }
    }
}
