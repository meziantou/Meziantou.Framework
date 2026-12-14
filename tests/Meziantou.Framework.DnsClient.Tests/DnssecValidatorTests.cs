using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.DnsClient.Internal;
using Meziantou.Framework.DnsClient.Protocol;
using Meziantou.Framework.DnsClient.Query;
using Meziantou.Framework.DnsClient.Response;
using Meziantou.Framework.DnsClient.Response.Records;
using DnsResponseCode = Meziantou.Framework.DnsClient.Response.DnsResponseCode;

namespace Meziantou.Framework.DnsClient.Tests;

public sealed class DnssecValidatorTests
{
    [Fact]
    public async Task ValidateAsync_SecurePositiveA()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.PositiveAResponse);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public async Task ValidateAsync_SecureCnameAndA()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.CnameResponse);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_SecureNxDomain()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.NxDomainResponse);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_BogusNxDomain_WhenWildcardDenialIsMissing()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.NxDomainMissingWildcardDenialResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidDenialProof);
    }

    [Fact]
    public async Task ValidateAsync_BogusNxDomain_WhenDenialComesFromAnUnrelatedZone()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.CrossZoneDenialResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidDenialProof);
    }

    [Fact]
    public async Task ValidateAsync_BogusWhenSignatureBytesAreTampered()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.TamperedSignatureResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.SignatureVerificationFailed);
    }

    [Fact]
    public async Task ValidateAsync_BogusWhenSignatureIsNotYetValid()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.NotYetValidSignatureResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.SignatureNotYetValid);
    }

    [Fact]
    public async Task ValidateAsync_BogusWhenKeyTagDoesNotMatchAnyDnskey()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.WrongKeyTagResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.MissingDnskey);
    }

    // The DS query for www.example.com gets a genuine signed proof that there is no DS there. The name is not a zone
    // cut, so the proof must not turn the stripped answer into an Insecure one.
    [Theory]
    [InlineData(WwwDsProof.NsecNoData)]
    [InlineData(WwwDsProof.Nsec3NoData)]
    [InlineData(WwwDsProof.NxDomain)]
    [InlineData(WwwDsProof.Nsec3OptOutWithoutClosestEncloser)]
    public async Task ValidateAsync_BogusWhenRrsigIsStrippedFromASignedZone(WwwDsProof wwwDsProof)
    {
        var fixture = DnssecTestFixture.Create(wwwDsProof: wwwDsProof);
        var result = await fixture.ValidateAsync(fixture.StrippedSignatureResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.MissingRrsig);
    }

    [Fact]
    public async Task ValidateAsync_BogusWhenRrsigSignerIsNotAZoneApex()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.NonApexSignerResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_BogusNoDataWithoutDenialRecordsInASignedZone()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.NoDataWithoutDenialResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidDenialProof);
    }

    [Fact]
    public async Task ValidateAsync_BogusNxDomainWithoutDenialRecordsInASignedZone()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.NxDomainWithoutDenialResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidDenialProof);
    }

    [Fact]
    public async Task ValidateAsync_InsecureUnsignedDelegationProvenByNsec3()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.Nsec3InsecureDelegationResponse);

        Assert.Equal(DnssecValidationStatus.Insecure, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.MissingDs);
    }

    [Fact]
    public async Task ValidateAsync_InsecureUnsignedDelegationProvenByNsec3OptOut()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.Nsec3OptOutInsecureDelegationResponse);

        Assert.Equal(DnssecValidationStatus.Insecure, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.MissingDs);
    }

    [Fact]
    public async Task ValidateAsync_InsecureDnameChainKeepsTheDname()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.InsecureDnameResponse);

        Assert.Equal(DnssecValidationStatus.Insecure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_BogusWhenADnameRewritesNamesBelowItsOwner()
    {
        // example.com DNAME a.example.com rewrites www.example.com to www.a.example.com, then to www.a.a.example.com, ...
        var fixture = DnssecTestFixture.Create();
        var dname = CreateRecord(new DnsDnameRecord { Target = "a.example.com" }, "example.com", DnsQueryType.DNAME);
        var response = CreateMessage("www.example.com", DnsQueryType.A, [dname]);

        var result = await Task.Run(() => fixture.ValidateAsync(response), TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidData);
    }

    [Fact]
    public async Task ValidateAsync_BogusWhenTheCnameChainIsTooLong()
    {
        var fixture = DnssecTestFixture.Create();
        var cnames = Enumerable.Range(0, DnssecValidator.MaxAnswerChainLength + 1)
            .Select(index => CreateRecord(new DnsCnameRecord { CanonicalName = $"c{index + 1}.example.com" }, $"c{index}.example.com", DnsQueryType.CNAME));
        var response = CreateMessage("c0.example.com", DnsQueryType.A, [.. cnames]);

        var result = await fixture.ValidateAsync(response);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidData);
    }

    // Inputs of the dns-client-dnssec and dns-client-dnssec-signed fuzz targets: the current time (4 bytes), the length of
    // the response (2 bytes), then the response. Their DNAME records rewrite a name into a longer one forever.
    [Theory]
    [InlineData("6955b900012e42428190000100040000000105616c696f00000e010000000027000000000100000603577777c012c00c00760000050d0300000e1069570a80692c67800000010001c00c0005000100000e01000000002760000000010000000000000000002700000000")]
    [InlineData("6955b90011263d428190000100040000000105616c69000000000000000000050001000000000000000000000000002200000000ffff0000004000000000000027000000000000000201c00c002e000100000e10005f00010d0300000e1069570a80695467803039076578616d706c00296503636f6d00000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f202122232425262728292a2b2c2d2e2f303234363931333537383a3b3c3d3e3f000029100000008000000000c94242819000010002000000010000300001000030000100000e1000440101030d0102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f2021222324252627287f2a2b2c2d2e2f303132333435363778393a3b3c3d3e3f4000002e000100000e10005300300d0000000e1069570a8069546703636f6d00803039000f10111213131415161718191a1b1c1d1e1f20212223242526252800000000000000000000000022")]
    public async Task ValidateAsync_FuzzedDnameChainCompletes(string hex)
    {
        var input = Convert.FromHexString(hex);
        var now = DateTimeOffset.FromUnixTimeSeconds(BinaryPrimitives.ReadUInt32BigEndian(input));
        var response = DnsMessageEncoder.DecodeResponse(input.AsSpan(6), preserveRawRecordData: true);
        var validator = new DnssecValidator(
            (_, _) => throw new DnsProtocolException("The test has no response for this query."),
            DnssecTrustAnchors.Root,
            new FixedTimeProvider(now),
            ednsUdpPayloadSize: 1232);

        var result = await Task.Run(() => validator.ValidateAsync(response, CancellationToken.None), TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.NotEqual(DnssecValidationStatus.Secure, result.Status);
        Assert.NotEmpty(result.Issues);
    }

    [Fact]
    public async Task ValidateAsync_BogusWhenAnswerContainsAnUnrelatedOwnerName()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.ExtraOwnerResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidData && issue.Name is "evil.invalid");
    }

    [Fact]
    public async Task ValidateAsync_BogusWhenAnswerContainsAnotherClass()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.ExtraClassResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidData);
    }

    [Fact]
    public async Task ValidateAsync_IgnoresAnswerOfAnotherClassWhenSelectingTheAnswer()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.OtherClassFirstResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidData);
        Assert.DoesNotContain(result.Issues, issue => issue.Code is DnssecValidationIssueCode.SignatureVerificationFailed);
    }

    [Fact]
    public async Task ValidateAsync_BogusNxDomainWithAnAnswer()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.NxDomainWithAnswerResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_SecureDnameWithSynthesizedCname()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.SignedDnameResponse);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public async Task ValidateAsync_SecureDnameWithoutSynthesizedCname()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.DnameWithoutCnameResponse);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_BogusWhenCnameDoesNotMatchTheDnameSynthesis()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.ForgedSynthesizedCnameResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.MissingRrsig);
    }

    [Fact]
    public async Task ValidateAsync_SecureNxDomainAfterDname()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.NxDomainAfterDnameResponse);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_SecureNoDataAfterCname()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.CnameNoDataResponse);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_BogusNoDataAfterCnameWithoutDenialRecords()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.CnameNoDataWithoutDenialResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidDenialProof);
    }

    [Fact]
    public async Task ValidateAsync_BogusNoDataAfterCnameWhenTheTargetHasTheType()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.CnameToExistingDataResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidDenialProof);
    }

    [Fact]
    public async Task ValidateAsync_SecureWildcardNoDataWithNsec()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.WildcardNoDataNsecResponse);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_SecureWildcardNoDataAfterCname()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.CnameToWildcardNoDataResponse);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_BogusWildcardNoDataWhenTheWildcardHasTheType()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.WildcardNoDataForExistingTypeResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidDenialProof);
    }

    [Fact]
    public async Task ValidateAsync_SecureWildcardNoDataWhenTheRrsigLabelsDoNotCountTheWildcardLabel()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.WildcardNoDataRfcLabelsResponse);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_BogusNoDataWhenTheNsecOfAWildcardIsMovedToTheQueriedName()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.MovedWildcardNsecNoDataResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidData);
    }

    [Fact]
    public async Task ValidateAsync_BogusWhenTheNsecOfAWildcardIsMovedToProveAnUnsignedDelegation()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.MovedWildcardNsecDelegationResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.MissingRrsig);
    }

    [Theory]
    [InlineData(ParentZoneDenial.NsecNameErrorBelowTheCut)]
    [InlineData(ParentZoneDenial.NsecNoDataAtTheCut)]
    [InlineData(ParentZoneDenial.Nsec3NameErrorBelowTheCut)]
    [InlineData(ParentZoneDenial.Nsec3NoDataAtTheCut)]
    [InlineData(ParentZoneDenial.NsecWildcardProof)]
    [InlineData(ParentZoneDenial.Nsec3WildcardProof)]
    public async Task ValidateAsync_BogusWhenTheParentZoneDeniesANameOfTheChildZone(ParentZoneDenial denial)
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.ParentZoneDenialResponses[denial]);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidDenialProof);
    }

    [Fact]
    public async Task ValidateAsync_SecureNxDomainCoveredByTheNsecOfADelegation()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.NxDomainBesideADelegationResponse);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_SecureWildcardAnswerOfAChildZone()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.ChildWildcardAnswerResponse);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_SecureWildcardAnswerOfAChildZoneWhenTheProofHasAnExtraRrsigOfAnotherZone()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.ChildWildcardAnswerWithForeignRrsigResponse);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Theory]
    [InlineData(DenialRecordType.Nsec)]
    [InlineData(DenialRecordType.Nsec3)]
    public async Task ValidateAsync_BogusNxDomainBelowADname(DenialRecordType denialRecordType)
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.NxDomainBelowDnameResponses[denialRecordType]);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidDenialProof);
    }

    [Theory]
    [InlineData(DenialRecordType.Nsec)]
    [InlineData(DenialRecordType.Nsec3)]
    public async Task ValidateAsync_BogusNxDomainWhenTheWildcardExists(DenialRecordType denialRecordType)
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.NxDomainWithExistingWildcardResponses[denialRecordType]);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidDenialProof);
    }

    [Fact]
    public async Task ValidateAsync_SecureWildcardNoDataWithNsec3()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.WildcardNoDataNsec3Response);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_BogusWildcardNoDataWithNsec3WithoutNextCloserProof()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.WildcardNoDataNsec3WithoutNextCloserResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidDenialProof);
    }

    [Fact]
    public async Task ValidateAsync_SecureWildcardAnswerWithNsec()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.WildcardAnswerNsecResponse);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_BogusWildcardAnswerWhenTheNsecShowsADeeperClosestEncloser()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.WildcardAnswerWrongClosestEncloserNsecResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidDenialProof);
    }

    [Fact]
    public async Task ValidateAsync_SecureWildcardAnswerWithNsec3()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.WildcardAnswerNsec3Response);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_BogusWildcardAnswerWhenTheNsec3DoesNotCoverTheNextCloserName()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.WildcardAnswerWithoutNextCloserNsec3Response);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidDenialProof);
    }

    [Fact]
    public async Task ValidateAsync_SecureNxDomainWithNsec3()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.NxDomainNsec3Response);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_BogusNxDomainWhenTheNsec3DoesNotCoverTheNextCloserName()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.NxDomainNsec3WithoutNextCloserResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidDenialProof);
    }

    [Fact]
    public async Task ValidateAsync_SecureNxDomainAfterCname()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.NxDomainAfterCnameResponse);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_BogusWhenWildcardAnswerHasNoDenialOfTheQueriedName()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.WildcardWithoutDenialResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidDenialProof);
    }

    [Theory]
    [InlineData(ExtraRrsig.InvalidSignature)]
    [InlineData(ExtraRrsig.SignerNotAnAncestor)]
    public async Task ValidateAsync_BogusWhenWildcardAnswerWithoutDenialHasAnExtraRrsigWithoutWildcard(ExtraRrsig extraRrsig)
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(extraRrsig switch
        {
            ExtraRrsig.InvalidSignature => fixture.WildcardWithoutDenialWithInvalidRrsigResponse,
            ExtraRrsig.SignerNotAnAncestor => fixture.WildcardWithoutDenialWithForeignRrsigResponse,
            _ => throw new ArgumentOutOfRangeException(nameof(extraRrsig)),
        });

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidDenialProof);
    }

    [Fact]
    public async Task ValidateAsync_SecureWildcardAnswerWithAnExtraRrsigThatDoesNotVerify()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.WildcardAnswerNsecWithInvalidRrsigResponse);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_BogusWhenRrsigLabelsExceedTheOwnerLabels()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.LabelsAboveOwnerResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidData);
    }

    [Fact]
    public async Task ValidateAsync_BogusWhenAnswerDoesNotCorrespondToTheQuestion()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.UnrelatedAnswerResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidData);
    }

    [Fact]
    public async Task ValidateAsync_SecureNoData()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.NoDataResponse);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_InsecureUnsignedDelegation()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.InsecureUnsignedResponse);

        Assert.Equal(DnssecValidationStatus.Insecure, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.MissingDs);
    }

    [Fact]
    public async Task ValidateAsync_BogusExpiredSignature()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.ExpiredSignatureResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.SignatureExpired);
    }

    [Fact]
    public async Task ValidateAsync_BogusDsMismatch()
    {
        var fixture = DnssecTestFixture.Create(dsMismatch: true);
        var result = await fixture.ValidateAsync(fixture.PositiveAResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.DigestMismatch);
    }

    [Fact]
    public async Task ValidateAsync_BogusWhenSignerNameIsNotOwnerAncestor()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.CrossZoneSignedResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidData);
    }

    [Fact]
    public async Task ValidateAsync_BogusWhenDnskeyDoesNotHaveZoneKeyFlag()
    {
        var fixture = DnssecTestFixture.Create(exampleKeyFlags: 1);
        var result = await fixture.ValidateAsync(fixture.PositiveAResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_UnsupportedAlgorithm()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.UnsupportedAlgorithmResponse);

        Assert.Equal(DnssecValidationStatus.Indeterminate, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.UnsupportedAlgorithm);
    }

    // The examples of RFC 8080 section 6, with the signatures of erratum 4935 (the published ones are invalid)
    [Theory]
    [InlineData(15, "l02Woi0iS8Aa25FQkUd9RMzZHJpBoRQwAQEX1SxZJA4=", 3613, "3aa5ab37efce57f737fc1627013fee07bdf241bd10f3b1964ab55c78e79a304b", "oL9krJun7xfBOIWcGHi7mag5/hdZrKWw15jPGrHpjQeRAvTdszaPD+QLs3fx8A4M3e23mRZ9VrbpMngwcrqNAg==")]
    [InlineData(15, "zPnZ/QwEe7S8C5SPz2OfS5RR40ATk2/rYnE9xHIEijs=", 35217, "401781b934e392de492ec77ae2e15d70f6575a1c0bc59c5275c04ebe80c6614c", "zXQ0bkYgQTEFyfLyi9QoiY6D8ZdYo4wyUhVioYZXFdT410QPRITQSqJSnzQoSm5poJ7gD7AQR0O7KuI5k2pcBg==")]
    [InlineData(16, "3kgROaDjrh0H2iuixWBrc8g2EpBBLCdGzHmn+G2MpTPhpj/OiBVHHSfPodx1FYYUcJKm1MDpJtIA", 9713, "6ccf18d5bc5d7fc2fceb1d59d17321402f2aa8d368048db93dd811f5cb2b19c7", "3cPAHkmlnxcDHMyg7vFC34l0blBhuG1qpwLmjInI8w1CMB29FkEAIJUA0amxWndkmnBZ6SKiwZSAxGILn/NBtOXft0+Gj7FSvOKxE/07+4RQvE581N3Aj/JtIyaiYVdnYtyMWbSNyGEY2213WKsJlwEA")]
    [InlineData(16, "kkreGWoccSDmUBGAe7+zsbG6ZAFQp+syPmYUurBRQc3tDjeMCJcVMRDmgcNLp5HlHAMy12VoISsA", 38353, "645ff078b3568f5852b70cb60e8e696cc77b75bfaaffc118cf79cbda1ba28af4", "E1/oLjSGIbmLny/4fcgM1z4oL6aqo+izT3urCyHyvEp4Sp8Syg1eI+lJ57CSnZqjJP41O/9l4m0AsQ4f7qI1gVnML8vWWiyW2KXhT9kuAICUSxv5OWbf81Rq7Yu60npabODB0QFPb/rkW3kUZmQ0YQUA")]
    public void VerifySignature_Rfc8080Examples(byte algorithm, string publicKey, ushort keyTag, string dsDigest, string signature)
    {
        var key = CreateRecord(new DnsDnskeyRecord { Flags = 257, Protocol = 3, Algorithm = algorithm, PublicKey = Convert.FromBase64String(publicKey) }, "example.com", DnsQueryType.DNSKEY);
        Assert.Equal(keyTag, DnssecCanonicalizer.ComputeKeyTag(key));
        Assert.Equal(Convert.FromHexString(dsDigest), DnssecCanonicalizer.ComputeDigest("example.com", key, digestType: 2));
        Assert.True(DnssecCrypto.IsSupportedAlgorithm(algorithm));

        var mx = CreateRecord(new DnsMxRecord { Preference = 10, Exchange = "mail.example.com" }, "example.com", DnsQueryType.MX);
        var rrsig = CreateRecord(
            new DnsRrsigRecord
            {
                TypeCovered = DnsQueryType.MX,
                Algorithm = algorithm,
                Labels = 2,
                OriginalTtl = 3600,
                SignatureExpiration = 1440021600,
                SignatureInception = 1438207200,
                KeyTag = keyTag,
                SignerName = "example.com",
                Signature = Convert.FromBase64String(signature),
            },
            "example.com",
            DnsQueryType.RRSIG);
        var signedData = DnssecCanonicalizer.GetSignedData([mx], rrsig);

        Assert.Equal(DnssecSignatureVerificationStatus.Valid, DnssecCrypto.VerifySignature(key, signedData, rrsig.Signature));

        var tamperedSignature = rrsig.Signature.ToArray();
        tamperedSignature[^2] ^= 1;
        Assert.Equal(DnssecSignatureVerificationStatus.Invalid, DnssecCrypto.VerifySignature(key, signedData, tamperedSignature));

        var tamperedData = signedData.ToArray();
        tamperedData[^1] ^= 1;
        Assert.Equal(DnssecSignatureVerificationStatus.Invalid, DnssecCrypto.VerifySignature(key, tamperedData, rrsig.Signature));

        Assert.Equal(DnssecSignatureVerificationStatus.Invalid, DnssecCrypto.VerifySignature(key, signedData, rrsig.Signature[..^1]));
    }

    [Theory]
    [InlineData(15, 31)]
    [InlineData(15, 33)]
    [InlineData(16, 56)]
    [InlineData(16, 58)]
    public void VerifySignature_EdDsaKeyOfTheWrongLength_IsAnInvalidKey(byte algorithm, int keyLength)
    {
        var key = new DnsDnskeyRecord { Flags = 257, Protocol = 3, Algorithm = algorithm, PublicKey = new byte[keyLength] };

        Assert.Equal(DnssecSignatureVerificationStatus.InvalidKey, DnssecCrypto.VerifySignature(key, [1, 2, 3], new byte[algorithm is 15 ? 64 : 114]));
    }

    [Fact]
    public void ComputeKeyTag_AndDsDigest_ForIanaRootKsk2017()
    {
        var key = CreateRecord(
            new DnsDnskeyRecord
            {
                Flags = 257,
                Protocol = 3,
                Algorithm = 8,
                PublicKey = Convert.FromBase64String("AwEAAaz/tAm8yTn4Mfeh5eyI96WSVexTBAvkMgJzkKTOiW1vkIbzxeF3+/4RgWOq7HrxRixHlFlExOLAJr5emLvN7SWXgnLh4+B5xQlNVz8Og8kvArMtNROxVQuCaSnIDdD5LKyWbRd2n9WGe2R8PzgCmr3EgVLrjyBxWezF0jLHwVN8efS3rCj/EWgvIWgb9tarpVUDK/b58Da+sqqls3eNbuv7pr+eoZG+SrDK6nWeL3c6H5Apxz7LjVc1uTIdsIXxuOLYA4/ilBmSVIzuDWfdRUfhHdY6+cn8HFRm+2hM8AnXGXws9555KrUB5qihylGa8subX2Nn6UwNR1AkUTV74bU="),
            },
            ".",
            DnsQueryType.DNSKEY);

        Assert.Equal(20326, DnssecCanonicalizer.ComputeKeyTag(key));
        Assert.Equal("E06D44B80B8F1D39A95C0B0D7C65D08458E880409BBC683457104237C7F8EC8D", Convert.ToHexString(DnssecCanonicalizer.ComputeDigest(".", key, digestType: 2)));
    }

    [Fact]
    public void ComputeNsec3Hash_ReturnsEmptyWhenIterationCountExceedsCap()
    {
        var accepted = new DnsNsec3Record
        {
            HashAlgorithm = 1,
            Iterations = DnssecCanonicalizer.MaxNsec3Iterations,
        };
        var rejected = new DnsNsec3Record
        {
            HashAlgorithm = 1,
            Iterations = DnssecCanonicalizer.MaxNsec3Iterations + 1,
        };

        Assert.NotEmpty(DnssecCanonicalizer.ComputeNsec3Hash("www.example.com", accepted));
        Assert.Empty(DnssecCanonicalizer.ComputeNsec3Hash("www.example.com", rejected));
    }

    [Theory]
    [InlineData("www.example.com", "example.com", 3)]
    [InlineData(@"a\.b.example.com", "example.com", 3)]
    [InlineData(@"x\..y", "y", 2)]
    [InlineData(@"a\\.b", "b", 2)]
    public void GetParentNameAndCountLabels_IgnoreEscapedDots(string name, string parent, int labels)
    {
        Assert.Equal(parent, DnssecCanonicalizer.GetParentName(name));
        Assert.Equal(labels, DnssecCanonicalizer.CountLabels(name));
        Assert.NotEmpty(DnssecCanonicalizer.ComputeNsec3Hash(DnssecCanonicalizer.GetParentName(name), new DnsNsec3Record { HashAlgorithm = 1 }));
    }

    [Theory]
    [InlineData("www.example.com", 3)]
    [InlineData("*.example.com", 2)]
    [InlineData(@"\*.example.com", 2)]
    [InlineData(@"\042.example.com", 2)]
    [InlineData("*", 0)]
    [InlineData("a.*.example.com", 4)]
    [InlineData("**.example.com", 3)]
    [InlineData("", 0)]
    public void CountRrsigLabels_DoesNotCountALeadingWildcardLabel(string name, int labels)
    {
        Assert.Equal(labels, DnssecCanonicalizer.CountRrsigLabels(name));
    }

    [Fact]
    public void GetSignedData_UsesWildcardOwnerWhenRrsigLabelsAreLowerThanOwnerLabels()
    {
        var record = CreateRecord(new DnsARecord { Address = IPAddress.Parse("192.0.2.10") }, "www.example.com", DnsQueryType.A);
        var signature = CreateRecord(
            new DnsRrsigRecord
            {
                TypeCovered = DnsQueryType.A,
                Algorithm = 8,
                Labels = 2,
                OriginalTtl = 3600,
                SignatureExpiration = 1,
                SignatureInception = 0,
                KeyTag = 1,
                SignerName = "example.com",
            },
            "www.example.com",
            DnsQueryType.RRSIG);

        var signedData = DnssecCanonicalizer.GetSignedData([record], signature);

        Assert.Contains((byte)'*', signedData);
    }

    [Theory]
    [InlineData(3, "03777777" + "076578616D706C6503636F6D00")] // www.example.com
    [InlineData(2, "012A" + "076578616D706C6503636F6D00")] // *.example.com
    [InlineData(0, "012A" + "00")] // *
    public void GetSignedData_WritesTheRecordsInCanonicalOrder(byte labels, string ownerName)
    {
        // The RDATA has duplicates, and values that are a prefix of another one
        DnsRecord[] rrset =
        [
            CreateTxtRecord("WWW.Example.COM", "b"),
            CreateTxtRecord("www.example.com", "a", "b"),
            CreateTxtRecord("www.EXAMPLE.com.", "a"),
            CreateTxtRecord("www.example.com", "aa"),
            CreateTxtRecord("WWW.Example.COM", "a"),
        ];
        var signature = CreateRecord(
            new DnsRrsigRecord
            {
                TypeCovered = DnsQueryType.TXT,
                Algorithm = 8,
                Labels = labels,
                OriginalTtl = 3600,
                SignatureExpiration = 0x01020304,
                SignatureInception = 0x05060708,
                KeyTag = 0x090A,
                SignerName = "Example.COM",
            },
            "www.example.com",
            DnsQueryType.RRSIG);

        // Owner name, type TXT, class IN, and the original TTL
        var recordStart = ownerName + "0010" + "0001" + "00000E10";
        var expected = "0010" + "08" + labels.ToString("X2", CultureInfo.InvariantCulture) + "00000E10" + "01020304" + "05060708" + "090A" + "076578616D706C6503636F6D00"
            + recordStart + "0002" + "0161"
            + recordStart + "0002" + "0161"
            + recordStart + "0004" + "01610162"
            + recordStart + "0002" + "0162"
            + recordStart + "0003" + "026161";
        Assert.Equal(expected, Convert.ToHexString(DnssecCanonicalizer.GetSignedData(rrset, signature)));

        static DnsRecord CreateTxtRecord(string name, params string[] text)
        {
            var record = CreateRecord(new DnsTxtRecord { Text = text }, name, DnsQueryType.TXT);
            record.Name = name; // CreateRecord downcases the name
            return record;
        }
    }

    [Fact]
    public void ComputeDigest_HashesTheCanonicalOwnerNameAndTheKey()
    {
        var key = CreateRecord(new DnsDnskeyRecord { Flags = 257, Protocol = 3, Algorithm = 8, PublicKey = [1, 2, 3, 4] }, "Example.COM", DnsQueryType.DNSKEY);
        var data = Convert.FromHexString("076578616D706C6503636F6D00" + "0101" + "03" + "08" + "01020304");

#pragma warning disable CA5350 // DNSSEC DS digest type 1 is SHA-1 by specification.
        Assert.Equal(SHA1.HashData(data), DnssecCanonicalizer.ComputeDigest("Example.COM", key, digestType: 1));
#pragma warning restore CA5350
        Assert.Equal(SHA256.HashData(data), DnssecCanonicalizer.ComputeDigest("Example.COM", key, digestType: 2));
        Assert.Equal(SHA384.HashData(data), DnssecCanonicalizer.ComputeDigest("Example.COM", key, digestType: 4));
        Assert.Empty(DnssecCanonicalizer.ComputeDigest("Example.COM", key, digestType: 9));
    }

    public enum WwwDsProof
    {
        NsecNoData,
        Nsec3NoData,
        NxDomain,
        Nsec3OptOutWithoutClosestEncloser,
    }

    public enum ExtraRrsig
    {
        InvalidSignature,
        SignerNotAnAncestor,
    }

    public enum ParentZoneDenial
    {
        NsecNameErrorBelowTheCut,
        NsecNoDataAtTheCut,
        Nsec3NameErrorBelowTheCut,
        Nsec3NoDataAtTheCut,
        NsecWildcardProof,
        Nsec3WildcardProof,
    }

    public enum DenialRecordType
    {
        Nsec,
        Nsec3,
    }

    private sealed class DnssecTestFixture
    {
        private DnssecTestFixture(IReadOnlyDictionary<QueryKey, DnsResponseMessage> responses, IReadOnlyList<DnssecTrustAnchor> trustAnchors, TimeProvider timeProvider)
        {
            Responses = responses;
            TrustAnchors = trustAnchors;
            TimeProvider = timeProvider;
        }

        private IReadOnlyDictionary<QueryKey, DnsResponseMessage> Responses { get; }

        private IReadOnlyList<DnssecTrustAnchor> TrustAnchors { get; }

        private TimeProvider TimeProvider { get; }

        public required DnsResponseMessage PositiveAResponse { get; init; }

        public required DnsResponseMessage CnameResponse { get; init; }

        public required DnsResponseMessage NxDomainResponse { get; init; }

        public required DnsResponseMessage NoDataResponse { get; init; }

        public required DnsResponseMessage InsecureUnsignedResponse { get; init; }

        public required DnsResponseMessage ExpiredSignatureResponse { get; init; }

        public required DnsResponseMessage CrossZoneSignedResponse { get; init; }

        public required DnsResponseMessage UnsupportedAlgorithmResponse { get; init; }

        public required DnsResponseMessage NxDomainMissingWildcardDenialResponse { get; init; }

        public required DnsResponseMessage CrossZoneDenialResponse { get; init; }

        public required DnsResponseMessage TamperedSignatureResponse { get; init; }

        public required DnsResponseMessage NotYetValidSignatureResponse { get; init; }

        public required DnsResponseMessage WrongKeyTagResponse { get; init; }

        public required DnsResponseMessage StrippedSignatureResponse { get; init; }

        public required DnsResponseMessage WildcardWithoutDenialResponse { get; init; }

        public required DnsResponseMessage WildcardWithoutDenialWithInvalidRrsigResponse { get; init; }

        public required DnsResponseMessage WildcardWithoutDenialWithForeignRrsigResponse { get; init; }

        public required DnsResponseMessage WildcardAnswerNsecWithInvalidRrsigResponse { get; init; }

        public required DnsResponseMessage LabelsAboveOwnerResponse { get; init; }

        public required DnsResponseMessage UnrelatedAnswerResponse { get; init; }

        public required DnsResponseMessage NonApexSignerResponse { get; init; }

        public required DnsResponseMessage NoDataWithoutDenialResponse { get; init; }

        public required DnsResponseMessage NxDomainWithoutDenialResponse { get; init; }

        public required DnsResponseMessage Nsec3InsecureDelegationResponse { get; init; }

        public required DnsResponseMessage Nsec3OptOutInsecureDelegationResponse { get; init; }

        public required DnsResponseMessage InsecureDnameResponse { get; init; }

        public required DnsResponseMessage ExtraOwnerResponse { get; init; }

        public required DnsResponseMessage ExtraClassResponse { get; init; }

        public required DnsResponseMessage OtherClassFirstResponse { get; init; }

        public required DnsResponseMessage NxDomainWithAnswerResponse { get; init; }

        public required DnsResponseMessage NxDomainAfterCnameResponse { get; init; }

        public required DnsResponseMessage SignedDnameResponse { get; init; }

        public required DnsResponseMessage DnameWithoutCnameResponse { get; init; }

        public required DnsResponseMessage ForgedSynthesizedCnameResponse { get; init; }

        public required DnsResponseMessage NxDomainAfterDnameResponse { get; init; }

        public required DnsResponseMessage CnameNoDataResponse { get; init; }

        public required DnsResponseMessage CnameNoDataWithoutDenialResponse { get; init; }

        public required DnsResponseMessage CnameToExistingDataResponse { get; init; }

        public required DnsResponseMessage WildcardNoDataNsecResponse { get; init; }

        public required DnsResponseMessage CnameToWildcardNoDataResponse { get; init; }

        public required DnsResponseMessage WildcardNoDataForExistingTypeResponse { get; init; }

        public required DnsResponseMessage WildcardNoDataRfcLabelsResponse { get; init; }

        public required DnsResponseMessage MovedWildcardNsecNoDataResponse { get; init; }

        public required DnsResponseMessage MovedWildcardNsecDelegationResponse { get; init; }

        public required DnsResponseMessage WildcardNoDataNsec3Response { get; init; }

        public required DnsResponseMessage WildcardNoDataNsec3WithoutNextCloserResponse { get; init; }

        public required DnsResponseMessage WildcardAnswerNsecResponse { get; init; }

        public required DnsResponseMessage WildcardAnswerWrongClosestEncloserNsecResponse { get; init; }

        public required DnsResponseMessage WildcardAnswerNsec3Response { get; init; }

        public required DnsResponseMessage WildcardAnswerWithoutNextCloserNsec3Response { get; init; }

        public required DnsResponseMessage NxDomainNsec3Response { get; init; }

        public required DnsResponseMessage NxDomainNsec3WithoutNextCloserResponse { get; init; }

        public required Dictionary<ParentZoneDenial, DnsResponseMessage> ParentZoneDenialResponses { get; init; }

        public required DnsResponseMessage NxDomainBesideADelegationResponse { get; init; }

        public required DnsResponseMessage ChildWildcardAnswerResponse { get; init; }

        public required DnsResponseMessage ChildWildcardAnswerWithForeignRrsigResponse { get; init; }

        public required Dictionary<DenialRecordType, DnsResponseMessage> NxDomainBelowDnameResponses { get; init; }

        public required Dictionary<DenialRecordType, DnsResponseMessage> NxDomainWithExistingWildcardResponses { get; init; }

        public static DnssecTestFixture Create(bool dsMismatch = false, ushort? exampleKeyFlags = null, WwwDsProof wwwDsProof = WwwDsProof.NsecNoData)
        {
            var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var timeProvider = new FixedTimeProvider(now);

            using var rootRsa = RSA.Create(2048);
            using var comRsa = RSA.Create(2048);
            using var exampleRsa = RSA.Create(2048);
            using var attackerRsa = RSA.Create(2048);
            using var childRsa = RSA.Create(2048);

            var rootKey = CreateDnskey(".", rootRsa);
            var comKey = CreateDnskey("com", comRsa);
            var exampleKey = CreateDnskey("example.com", exampleRsa);
            var attackerKey = CreateDnskey("attacker.example.com", attackerRsa);
            var childKey = CreateDnskey("child.example.com", childRsa);
            if (exampleKeyFlags is not null)
            {
                exampleKey.Flags = exampleKeyFlags.Value;
            }

            var trustAnchor = new DnssecTrustAnchor(".", DnssecCanonicalizer.ComputeKeyTag(rootKey), rootKey.Algorithm, 2, DnssecCanonicalizer.ComputeDigest(".", rootKey, digestType: 2));

            var responses = new Dictionary<QueryKey, DnsResponseMessage>();
            var rootDnskeySignature = CreateSignature([rootKey], DnsQueryType.DNSKEY, ".", rootKey, rootRsa, now);
            responses.Add(new(".", DnsQueryType.DNSKEY), CreateMessage(".", DnsQueryType.DNSKEY, [rootKey, rootDnskeySignature]));

            var comDs = CreateDs("com", comKey);
            var comDsSignature = CreateSignature([comDs], DnsQueryType.DS, ".", rootKey, rootRsa, now);
            responses.Add(new("com", DnsQueryType.DS), CreateMessage("com", DnsQueryType.DS, [comDs, comDsSignature]));

            var comDnskeySignature = CreateSignature([comKey], DnsQueryType.DNSKEY, "com", comKey, comRsa, now);
            responses.Add(new("com", DnsQueryType.DNSKEY), CreateMessage("com", DnsQueryType.DNSKEY, [comKey, comDnskeySignature]));

            var exampleDs = CreateDs("example.com", exampleKey);
            if (dsMismatch)
            {
                exampleDs.Digest = SHA256.HashData("wrong digest"u8);
            }

            var exampleDsSignature = CreateSignature([exampleDs], DnsQueryType.DS, "com", comKey, comRsa, now);
            responses.Add(new("example.com", DnsQueryType.DS), CreateMessage("example.com", DnsQueryType.DS, [exampleDs, exampleDsSignature]));

            var exampleDnskeySignature = CreateSignature([exampleKey], DnsQueryType.DNSKEY, "example.com", exampleKey, exampleRsa, now);
            responses.Add(new("example.com", DnsQueryType.DNSKEY), CreateMessage("example.com", DnsQueryType.DNSKEY, [exampleKey, exampleDnskeySignature]));

            var attackerDs = CreateDs("attacker.example.com", attackerKey);
            var attackerDsSignature = CreateSignature([attackerDs], DnsQueryType.DS, "example.com", exampleKey, exampleRsa, now);
            responses.Add(new("attacker.example.com", DnsQueryType.DS), CreateMessage("attacker.example.com", DnsQueryType.DS, [attackerDs, attackerDsSignature]));

            var attackerDnskeySignature = CreateSignature([attackerKey], DnsQueryType.DNSKEY, "attacker.example.com", attackerKey, attackerRsa, now);
            responses.Add(new("attacker.example.com", DnsQueryType.DNSKEY), CreateMessage("attacker.example.com", DnsQueryType.DNSKEY, [attackerKey, attackerDnskeySignature]));

            var childDs = CreateDs("child.example.com", childKey);
            var childDsSignature = CreateSignature([childDs], DnsQueryType.DS, "example.com", exampleKey, exampleRsa, now);
            responses.Add(new("child.example.com", DnsQueryType.DS), CreateMessage("child.example.com", DnsQueryType.DS, [childDs, childDsSignature]));

            var childDnskeySignature = CreateSignature([childKey], DnsQueryType.DNSKEY, "child.example.com", childKey, childRsa, now);
            responses.Add(new("child.example.com", DnsQueryType.DNSKEY), CreateMessage("child.example.com", DnsQueryType.DNSKEY, [childKey, childDnskeySignature]));

            var unsignedDsDenial = CreateNsec("unsigned.com", "z.com", [DnsQueryType.NS, DnsQueryType.NSEC, DnsQueryType.RRSIG]);
            var unsignedDsDenialSignature = CreateSignature([unsignedDsDenial], DnsQueryType.NSEC, "com", comKey, comRsa, now);
            responses.Add(new("unsigned.com", DnsQueryType.DS), CreateMessage("unsigned.com", DnsQueryType.DS, [], [unsignedDsDenial, unsignedDsDenialSignature]));

            var a = CreateRecord(new DnsARecord { Address = IPAddress.Parse("192.0.2.1") }, "www.example.com", DnsQueryType.A);
            var aSignature = CreateSignature([a], DnsQueryType.A, "example.com", exampleKey, exampleRsa, now);
            var positiveAResponse = CreateMessage("www.example.com", DnsQueryType.A, [a, aSignature]);
            var crossZoneSignature = CreateSignature([a], DnsQueryType.A, "attacker.example.com", attackerKey, attackerRsa, now);
            var crossZoneSignedResponse = CreateMessage("www.example.com", DnsQueryType.A, [a, crossZoneSignature]);

            var alias = CreateRecord(new DnsCnameRecord { CanonicalName = "www.example.com" }, "alias.example.com", DnsQueryType.CNAME);
            var aliasSignature = CreateSignature([alias], DnsQueryType.CNAME, "example.com", exampleKey, exampleRsa, now);
            var cnameResponse = CreateMessage("alias.example.com", DnsQueryType.A, [alias, aliasSignature, a, aSignature]);

            // A complete RFC 4035 5.4 NXDOMAIN proof needs two NSECs: one covering the queried name, and one showing
            // that no wildcard at the closest encloser could have answered it.
            var nxDomainNsec = CreateNsec("a.example.com", "z.example.com", [DnsQueryType.NSEC, DnsQueryType.RRSIG]);
            var nxDomainNsecSignature = CreateSignature([nxDomainNsec], DnsQueryType.NSEC, "example.com", exampleKey, exampleRsa, now);
            var nxDomainWildcardNsec = CreateNsec("example.com", "a.example.com", [DnsQueryType.SOA, DnsQueryType.NS, DnsQueryType.DNSKEY, DnsQueryType.NSEC, DnsQueryType.RRSIG]);
            var nxDomainWildcardNsecSignature = CreateSignature([nxDomainWildcardNsec], DnsQueryType.NSEC, "example.com", exampleKey, exampleRsa, now);
            var nxDomainResponse = CreateMessage("missing.example.com", DnsQueryType.A, [], [nxDomainNsec, nxDomainNsecSignature, nxDomainWildcardNsec, nxDomainWildcardNsecSignature], DnsResponseCode.NameError);

            // The same response without the wildcard denial: signed, covering, but not a complete proof.
            var nxDomainMissingWildcardDenialResponse = CreateMessage("missing.example.com", DnsQueryType.A, [], [nxDomainNsec, nxDomainNsecSignature], DnsResponseCode.NameError);

            // A genuine, correctly signed NSEC from a zone the attacker controls, replayed to deny a name in another zone.
            var attackerNsec = CreateNsec("a.attacker.example.com", "z.attacker.example.com", [DnsQueryType.NSEC, DnsQueryType.RRSIG]);
            var attackerNsecSignature = CreateSignature([attackerNsec], DnsQueryType.NSEC, "attacker.example.com", attackerKey, attackerRsa, now);
            var crossZoneDenialResponse = CreateMessage("missing.example.com", DnsQueryType.A, [], [attackerNsec, attackerNsecSignature], DnsResponseCode.NameError);

            var noDataNsec = CreateNsec("www.example.com", "z.example.com", [DnsQueryType.A, DnsQueryType.NSEC, DnsQueryType.RRSIG]);
            var noDataNsecSignature = CreateSignature([noDataNsec], DnsQueryType.NSEC, "example.com", exampleKey, exampleRsa, now);
            var noDataResponse = CreateMessage("www.example.com", DnsQueryType.MX, [], [noDataNsec, noDataNsecSignature]);

            // The genuine answers of the signed zone to the DS query for www.example.com: none of them is the proof of an
            // unsigned delegation, because www.example.com is not a zone cut.
            responses.Add(new("www.example.com", DnsQueryType.DS), wwwDsProof switch
            {
                WwwDsProof.NsecNoData => CreateMessage("www.example.com", DnsQueryType.DS, [], [noDataNsec, noDataNsecSignature]),
                WwwDsProof.Nsec3NoData => CreateSignedMessage("www.example.com", DnsQueryType.DS, [CreateNsec3("example.com", HashNsec3("www.example.com"), Increment(HashNsec3("www.example.com")), flags: 0, [DnsQueryType.A, DnsQueryType.RRSIG])], exampleKey, exampleRsa, now),
                WwwDsProof.NxDomain => CreateMessage("www.example.com", DnsQueryType.DS, [], [nxDomainNsec, nxDomainNsecSignature, nxDomainWildcardNsec, nxDomainWildcardNsecSignature], DnsResponseCode.NameError),
                WwwDsProof.Nsec3OptOutWithoutClosestEncloser => CreateSignedMessage("www.example.com", DnsQueryType.DS, [CreateNsec3("example.com", Decrement(HashNsec3("www.example.com")), Increment(HashNsec3("www.example.com")), flags: 1, [DnsQueryType.A, DnsQueryType.RRSIG])], exampleKey, exampleRsa, now),
                _ => throw new ArgumentOutOfRangeException(nameof(wwwDsProof)),
            });

            // nsec3cut.example.com is an unsigned delegation: the NSEC3 matching it has the NS bit and neither SOA nor DS
            responses.Add(new("nsec3cut.example.com", DnsQueryType.DS), CreateSignedMessage("nsec3cut.example.com", DnsQueryType.DS, [CreateNsec3("example.com", HashNsec3("nsec3cut.example.com"), Increment(HashNsec3("nsec3cut.example.com")), flags: 0, [DnsQueryType.NS])], exampleKey, exampleRsa, now));
            var nsec3InsecureDelegationResponse = CreateMessage("host.nsec3cut.example.com", DnsQueryType.A, [CreateRecord(new DnsARecord { Address = IPAddress.Parse("192.0.2.30") }, "host.nsec3cut.example.com", DnsQueryType.A)]);

            // optout.example.com is in an opt-out span: the closest encloser example.com is proven, and the NSEC3 covering
            // the next closer name has the Opt-Out flag (RFC 5155 section 8.6).
            responses.Add(new("optout.example.com", DnsQueryType.DS), CreateSignedMessage(
                "optout.example.com",
                DnsQueryType.DS,
                [
                    CreateNsec3("example.com", HashNsec3("example.com"), Increment(HashNsec3("example.com")), flags: 0, [DnsQueryType.NS, DnsQueryType.SOA, DnsQueryType.RRSIG, DnsQueryType.DNSKEY]),
                    CreateNsec3("example.com", Decrement(HashNsec3("optout.example.com")), Increment(HashNsec3("optout.example.com")), flags: 1, [DnsQueryType.A, DnsQueryType.RRSIG]),
                ],
                exampleKey,
                exampleRsa,
                now));
            var nsec3OptOutInsecureDelegationResponse = CreateMessage("host.optout.example.com", DnsQueryType.A, [CreateRecord(new DnsARecord { Address = IPAddress.Parse("192.0.2.31") }, "host.optout.example.com", DnsQueryType.A)]);

            var unsignedA = CreateRecord(new DnsARecord { Address = IPAddress.Parse("192.0.2.200") }, "unsigned.com", DnsQueryType.A);
            var insecureUnsignedResponse = CreateMessage("unsigned.com", DnsQueryType.A, [unsignedA]);

            var insecureDnameResponse = CreateMessage(
                "x.a.unsigned.com",
                DnsQueryType.A,
                [
                    CreateRecord(new DnsDnameRecord { Target = "unsigned.com" }, "a.unsigned.com", DnsQueryType.DNAME),
                    CreateRecord(new DnsCnameRecord { CanonicalName = "x.unsigned.com" }, "x.a.unsigned.com", DnsQueryType.CNAME),
                    CreateRecord(new DnsARecord { Address = IPAddress.Parse("192.0.2.201") }, "x.unsigned.com", DnsQueryType.A),
                ]);

            var expiredSignature = CreateSignature([a], DnsQueryType.A, "example.com", exampleKey, exampleRsa, now, TimeSpan.FromHours(-3), TimeSpan.FromHours(-2));
            var expiredSignatureResponse = CreateMessage("www.example.com", DnsQueryType.A, [a, expiredSignature]);

            var unsupportedSignature = CreateUnsupportedSignature(a, exampleKey, now);
            var unsupportedAlgorithmResponse = CreateMessage("www.example.com", DnsQueryType.A, [a, unsupportedSignature]);

            // A signature whose bytes were altered must not verify.
            var tamperedSignature = CloneSignature(aSignature);
            tamperedSignature.Signature[0] ^= 0xFF;
            var tamperedSignatureResponse = CreateMessage("www.example.com", DnsQueryType.A, [a, tamperedSignature]);

            var notYetValidSignature = CreateSignature([a], DnsQueryType.A, "example.com", exampleKey, exampleRsa, now, TimeSpan.FromHours(2), TimeSpan.FromHours(3));
            var notYetValidSignatureResponse = CreateMessage("www.example.com", DnsQueryType.A, [a, notYetValidSignature]);

            var wrongKeyTagSignature = CloneSignature(aSignature);
            wrongKeyTagSignature.KeyTag = unchecked((ushort)(wrongKeyTagSignature.KeyTag + 1));
            var wrongKeyTagResponse = CreateMessage("www.example.com", DnsQueryType.A, [a, wrongKeyTagSignature]);

            // The zone is signed, so an answer with the RRSIG removed must be Bogus rather than treated as unsigned.
            var strippedSignatureResponse = CreateMessage("www.example.com", DnsQueryType.A, [a]);

            // A forged answer signed by the attacker's key, with a signer name that is not a zone apex: the signed proof
            // that www.example.com has no DS must not make it an unsigned zone.
            var nonApexSignature = CreateSignature([a], DnsQueryType.A, "www.example.com", attackerKey, attackerRsa, now);
            var nonApexSignerResponse = CreateMessage("www.example.com", DnsQueryType.A, [a, nonApexSignature]);

            // Forged negative answers without their NSEC records, for a name of the signed zone
            var noDataWithoutDenialResponse = CreateMessage("www.example.com", DnsQueryType.MX, []);
            var nxDomainWithoutDenialResponse = CreateMessage("www.example.com", DnsQueryType.A, [], responseCode: DnsResponseCode.NameError);

            // A genuine signed answer with an extra unsigned RRset that does not answer the question
            var evilA = CreateRecord(new DnsARecord { Address = IPAddress.Parse("203.0.113.66") }, "evil.invalid", DnsQueryType.A);
            var extraOwnerResponse = CreateMessage("www.example.com", DnsQueryType.A, [a, aSignature, evilA]);

            var chaosA = CreateRecord(new DnsARecord { Address = IPAddress.Parse("203.0.113.67") }, "www.example.com", DnsQueryType.A);
            chaosA.RecordClass = DnsQueryClass.CH;
            var extraClassResponse = CreateMessage("www.example.com", DnsQueryType.A, [a, aSignature, chaosA]);
            var otherClassFirstResponse = CreateMessage("www.example.com", DnsQueryType.A, [chaosA, a, aSignature]);

            // A genuine NXDOMAIN proof with an unsigned answer for the name it denies
            var forgedMissingA = CreateRecord(new DnsARecord { Address = IPAddress.Parse("203.0.113.68") }, "missing.example.com", DnsQueryType.A);
            var nxDomainWithAnswerResponse = CreateMessage("missing.example.com", DnsQueryType.A, [forgedMissingA], [nxDomainNsec, nxDomainNsecSignature, nxDomainWildcardNsec, nxDomainWildcardNsecSignature], DnsResponseCode.NameError);

            // A signed CNAME whose target does not exist: the NXDOMAIN proof is for the target of the CNAME
            var danglingAlias = CreateRecord(new DnsCnameRecord { CanonicalName = "missing.example.com" }, "dangling.example.com", DnsQueryType.CNAME);
            var danglingAliasSignature = CreateSignature([danglingAlias], DnsQueryType.CNAME, "example.com", exampleKey, exampleRsa, now);
            var nxDomainAfterCnameResponse = CreateMessage("dangling.example.com", DnsQueryType.A, [danglingAlias, danglingAliasSignature], [nxDomainNsec, nxDomainNsecSignature, nxDomainWildcardNsec, nxDomainWildcardNsecSignature], DnsResponseCode.NameError);

            // old.example.com is a signed DNAME to example.com. The CNAME a server synthesizes from it is not signed: it is
            // covered by the DNAME when it is the synthesis (RFC 6672 section 5.3.1).
            var dname = CreateRecord(new DnsDnameRecord { Target = "example.com" }, "old.example.com", DnsQueryType.DNAME);
            var dnameSignature = CreateSignature([dname], DnsQueryType.DNAME, "example.com", exampleKey, exampleRsa, now);
            var synthesizedCname = CreateRecord(new DnsCnameRecord { CanonicalName = "www.example.com" }, "www.old.example.com", DnsQueryType.CNAME);
            var signedDnameResponse = CreateMessage("www.old.example.com", DnsQueryType.A, [dname, dnameSignature, synthesizedCname, a, aSignature]);
            var dnameWithoutCnameResponse = CreateMessage("www.old.example.com", DnsQueryType.A, [dname, dnameSignature, a, aSignature]);
            var forgedCname = CreateRecord(new DnsCnameRecord { CanonicalName = "alias.example.com" }, "www.old.example.com", DnsQueryType.CNAME);
            var forgedSynthesizedCnameResponse = CreateMessage("www.old.example.com", DnsQueryType.A, [dname, dnameSignature, forgedCname, alias, aliasSignature, a, aSignature]);
            var missingSynthesizedCname = CreateRecord(new DnsCnameRecord { CanonicalName = "missing.example.com" }, "missing.old.example.com", DnsQueryType.CNAME);
            var nxDomainAfterDnameResponse = CreateMessage("missing.old.example.com", DnsQueryType.A, [dname, dnameSignature, missingSynthesizedCname], [nxDomainNsec, nxDomainNsecSignature, nxDomainWildcardNsec, nxDomainWildcardNsecSignature], DnsResponseCode.NameError);

            // A signed CNAME to a name that has no record of the queried type: the NODATA proof is for the target
            var cnameNoDataResponse = CreateMessage("alias.example.com", DnsQueryType.MX, [alias, aliasSignature], [noDataNsec, noDataNsecSignature]);
            var cnameNoDataWithoutDenialResponse = CreateMessage("alias.example.com", DnsQueryType.MX, [alias, aliasSignature]);
            var cnameToExistingDataResponse = CreateMessage("alias.example.com", DnsQueryType.A, [alias, aliasSignature], [noDataNsec, noDataNsecSignature]);

            // *.wild.example.com has only an A record. Its NSEC covers host.wild.example.com, so it proves both that the
            // name does not exist and that the wildcard that would answer it has no MX (RFC 4035 section 3.1.3.4).
            var wildcardNsec = CreateNsec("*.wild.example.com", "z.example.com", [DnsQueryType.A, DnsQueryType.NSEC, DnsQueryType.RRSIG]);
            var wildcardNsecSignature = CreateSignature([wildcardNsec], DnsQueryType.NSEC, "example.com", exampleKey, exampleRsa, now);
            var wildcardNoDataNsecResponse = CreateMessage("host.wild.example.com", DnsQueryType.MX, [], [wildcardNsec, wildcardNsecSignature]);
            var wildAlias = CreateRecord(new DnsCnameRecord { CanonicalName = "host.wild.example.com" }, "wildalias.example.com", DnsQueryType.CNAME);
            var wildAliasSignature = CreateSignature([wildAlias], DnsQueryType.CNAME, "example.com", exampleKey, exampleRsa, now);
            var cnameToWildcardNoDataResponse = CreateMessage("wildalias.example.com", DnsQueryType.MX, [wildAlias, wildAliasSignature], [wildcardNsec, wildcardNsecSignature]);
            var wildcardNoDataForExistingTypeResponse = CreateMessage("host.wild.example.com", DnsQueryType.A, [], [wildcardNsec, wildcardNsecSignature]);

            // The Labels field of the RRSIG of *.wild.example.com does not count the * label (RFC 4034 section 3.1.3)
            var wildcardNsecRfcSignature = CreateSignature([wildcardNsec], DnsQueryType.NSEC, "example.com", exampleKey, exampleRsa, now, inceptionOffset: null, expirationOffset: null, labels: 3);
            var wildcardNoDataRfcLabelsResponse = CreateMessage("host.wild.example.com", DnsQueryType.MX, [], [wildcardNsec, wildcardNsecRfcSignature]);

            // The NSEC record of *.example.com and its RRSIG (Labels = 2), published under another name: the signature
            // verifies for any name below example.com, but an NSEC record is never synthesized from a wildcard (RFC 4592
            // section 4.7). Here it denies the A record of www.example.com, then proves an unsigned delegation (NS without
            // SOA and DS) at evilcut.example.com, so that an unsigned answer below it would be Insecure.
            var wildcardOwnNsec = CreateNsec("*.example.com", "host.example.com", [DnsQueryType.TXT, DnsQueryType.NSEC, DnsQueryType.RRSIG]);
            var wildcardOwnNsecSignature = CreateSignature([wildcardOwnNsec], DnsQueryType.NSEC, "example.com", exampleKey, exampleRsa, now, inceptionOffset: null, expirationOffset: null, labels: 2);
            var movedWildcardNsecNoDataResponse = CreateMessage(
                "www.example.com",
                DnsQueryType.A,
                [],
                [CreateNsec("www.example.com", "host.example.com", [DnsQueryType.TXT, DnsQueryType.NSEC, DnsQueryType.RRSIG]), CreateRecord(CloneSignature(wildcardOwnNsecSignature), "www.example.com", DnsQueryType.RRSIG)]);

            var wildcardDelegationNsec = CreateNsec("*.example.com", "host.example.com", [DnsQueryType.NS, DnsQueryType.NSEC, DnsQueryType.RRSIG]);
            var wildcardDelegationNsecSignature = CreateSignature([wildcardDelegationNsec], DnsQueryType.NSEC, "example.com", exampleKey, exampleRsa, now, inceptionOffset: null, expirationOffset: null, labels: 2);
            responses.Add(new("evilcut.example.com", DnsQueryType.DS), CreateMessage(
                "evilcut.example.com",
                DnsQueryType.DS,
                [],
                [CreateNsec("evilcut.example.com", "host.example.com", [DnsQueryType.NS, DnsQueryType.NSEC, DnsQueryType.RRSIG]), CreateRecord(CloneSignature(wildcardDelegationNsecSignature), "evilcut.example.com", DnsQueryType.RRSIG)]));
            var movedWildcardNsecDelegationResponse = CreateMessage("host.evilcut.example.com", DnsQueryType.A, [CreateRecord(new DnsARecord { Address = IPAddress.Parse("203.0.113.69") }, "host.evilcut.example.com", DnsQueryType.A)]);

            // The NSEC3 version (RFC 5155 section 8.7): the closest encloser wild3.example.com, the NSEC3 covering the next
            // closer name host.wild3.example.com, and the NSEC3 of *.wild3.example.com without MX
            var wild3ClosestEncloser = CreateNsec3("example.com", HashNsec3("wild3.example.com"), Increment(HashNsec3("wild3.example.com")), flags: 0, []);
            var wild3NextCloser = CreateNsec3("example.com", Decrement(HashNsec3("host.wild3.example.com")), Increment(HashNsec3("host.wild3.example.com")), flags: 0, [DnsQueryType.A, DnsQueryType.RRSIG]);
            var wild3Wildcard = CreateNsec3("example.com", HashNsec3("*.wild3.example.com"), Increment(HashNsec3("*.wild3.example.com")), flags: 0, [DnsQueryType.A, DnsQueryType.RRSIG]);
            var wildcardNoDataNsec3Response = CreateSignedMessage("host.wild3.example.com", DnsQueryType.MX, [wild3ClosestEncloser, wild3NextCloser, wild3Wildcard], exampleKey, exampleRsa, now);
            var wildcardNoDataNsec3WithoutNextCloserResponse = CreateSignedMessage("host.wild3.example.com", DnsQueryType.MX, [wild3ClosestEncloser, wild3Wildcard], exampleKey, exampleRsa, now);

            // A genuine wildcard signature (Labels = 2, i.e. "*.example.com") replayed for a name that has real data,
            // with no NSEC proving the queried name is absent.
            var wildcardA = CreateRecord(new DnsARecord { Address = IPAddress.Parse("192.0.2.99") }, "shadowed.example.com", DnsQueryType.A);
            var wildcardSignature = CreateSignature([wildcardA], DnsQueryType.A, "example.com", exampleKey, exampleRsa, now, inceptionOffset: null, expirationOffset: null, labels: 2);
            var wildcardWithoutDenialResponse = CreateMessage("shadowed.example.com", DnsQueryType.A, [wildcardA, wildcardSignature]);

            // The same replay with one more RRSIG that covers all the labels of the owner name and does not verify: it must
            // not hide that the signature that verifies is the one of a wildcard
            var invalidExactSignature = CreateSignature([wildcardA], DnsQueryType.A, "example.com", exampleKey, exampleRsa, now);
            invalidExactSignature.Signature[0] ^= 0xFF;
            var wildcardWithoutDenialWithInvalidRrsigResponse = CreateMessage("shadowed.example.com", DnsQueryType.A, [wildcardA, wildcardSignature, invalidExactSignature]);
            var foreignExactSignature = CreateSignature([wildcardA], DnsQueryType.A, "attacker.example.com", attackerKey, attackerRsa, now);
            var wildcardWithoutDenialWithForeignRrsigResponse = CreateMessage("shadowed.example.com", DnsQueryType.A, [wildcardA, wildcardSignature, foreignExactSignature]);

            // An RRSIG whose Labels field is greater than the label count of the owner name (RFC 4035 section 5.3.1)
            var labelsAboveOwnerSignature = CreateSignature([a], DnsQueryType.A, "example.com", exampleKey, exampleRsa, now, inceptionOffset: null, expirationOffset: null, labels: 4);
            var labelsAboveOwnerResponse = CreateMessage("www.example.com", DnsQueryType.A, [a, labelsAboveOwnerSignature]);

            // An answer from *.example.com (Labels = 2): the NSEC covers host.example.com and shows that example.com is
            // its closest encloser, so the wildcard of the signature is the one that answers it
            var wildcardHostA = CreateRecord(new DnsARecord { Address = IPAddress.Parse("192.0.2.98") }, "host.example.com", DnsQueryType.A);
            var wildcardHostSignature = CreateSignature([wildcardHostA], DnsQueryType.A, "example.com", exampleKey, exampleRsa, now, inceptionOffset: null, expirationOffset: null, labels: 2);
            var wildcardAnswerNsecResponse = CreateMessage("host.example.com", DnsQueryType.A, [wildcardHostA, wildcardHostSignature], [nxDomainNsec, nxDomainNsecSignature]);
            var invalidHostSignature = CreateSignature([wildcardHostA], DnsQueryType.A, "example.com", exampleKey, exampleRsa, now);
            invalidHostSignature.Signature[0] ^= 0xFF;
            var wildcardAnswerNsecWithInvalidRrsigResponse = CreateMessage("host.example.com", DnsQueryType.A, [wildcardHostA, wildcardHostSignature, invalidHostSignature], [nxDomainNsec, nxDomainNsecSignature]);

            // The same wildcard signature replayed for x.a.example.com: a.example.com exists, so *.example.com does not
            // answer x.a.example.com. The NSEC covers x.a.example.com, but its owner shows that the closest encloser is
            // a.example.com, not the example.com of the signature (RFC 4035 section 5.3.4).
            var replayedWildcardA = CreateRecord(new DnsARecord { Address = IPAddress.Parse("192.0.2.97") }, "x.a.example.com", DnsQueryType.A);
            var replayedWildcardSignature = CreateSignature([replayedWildcardA], DnsQueryType.A, "example.com", exampleKey, exampleRsa, now, inceptionOffset: null, expirationOffset: null, labels: 2);
            var existingParentNsec = CreateNsec("a.example.com", "b.example.com", [DnsQueryType.A, DnsQueryType.NSEC, DnsQueryType.RRSIG]);
            var existingParentNsecSignature = CreateSignature([existingParentNsec], DnsQueryType.NSEC, "example.com", exampleKey, exampleRsa, now);
            var wildcardAnswerWrongClosestEncloserNsecResponse = CreateMessage("x.a.example.com", DnsQueryType.A, [replayedWildcardA, replayedWildcardSignature], [existingParentNsec, existingParentNsecSignature]);

            // The NSEC3 version (RFC 5155 section 8.8): the NSEC3 must cover the next closer name of the closest encloser
            // that the Labels field gives, host3.example.com here, and a.example.com for x.a.example.com
            var wildcardHost3A = CreateRecord(new DnsARecord { Address = IPAddress.Parse("192.0.2.96") }, "host3.example.com", DnsQueryType.A);
            var wildcardHost3Signature = CreateSignature([wildcardHost3A], DnsQueryType.A, "example.com", exampleKey, exampleRsa, now, inceptionOffset: null, expirationOffset: null, labels: 2);
            var wildcardAnswerNsec3Response = CreateMessage(
                "host3.example.com",
                DnsQueryType.A,
                [wildcardHost3A, wildcardHost3Signature],
                SignEach([CreateNsec3("example.com", Decrement(HashNsec3("host3.example.com")), Increment(HashNsec3("host3.example.com")), flags: 0, [DnsQueryType.A, DnsQueryType.RRSIG])], exampleKey, exampleRsa, now));
            var wildcardAnswerWithoutNextCloserNsec3Response = CreateMessage(
                "x.a.example.com",
                DnsQueryType.A,
                [replayedWildcardA, replayedWildcardSignature],
                SignEach([CreateNsec3("example.com", Decrement(HashNsec3("x.a.example.com")), Increment(HashNsec3("x.a.example.com")), flags: 0, [DnsQueryType.A, DnsQueryType.RRSIG])], exampleKey, exampleRsa, now));

            // An NSEC3 NXDOMAIN proof (RFC 5155 section 8.4): the NSEC3 matching the closest encloser example.com, the NSEC3
            // covering the next closer name, and the NSEC3 covering the wildcard *.example.com
            var closestEncloserNsec3 = CreateNsec3("example.com", HashNsec3("example.com"), Increment(HashNsec3("example.com")), flags: 0, [DnsQueryType.NS, DnsQueryType.SOA, DnsQueryType.RRSIG, DnsQueryType.DNSKEY]);
            var wildcardDenialNsec3 = CreateNsec3("example.com", Decrement(HashNsec3("*.example.com")), Increment(HashNsec3("*.example.com")), flags: 0, [DnsQueryType.A, DnsQueryType.RRSIG]);
            var nxDomainNsec3Response = CreateMessage(
                "missing3.example.com",
                DnsQueryType.A,
                [],
                SignEach([closestEncloserNsec3, CreateNsec3("example.com", Decrement(HashNsec3("missing3.example.com")), Increment(HashNsec3("missing3.example.com")), flags: 0, [DnsQueryType.A, DnsQueryType.RRSIG]), wildcardDenialNsec3], exampleKey, exampleRsa, now),
                DnsResponseCode.NameError);

            // The NSEC3 covers x.a.example.com, not the next closer name a.example.com of the claimed closest encloser: a
            // wildcard *.a.example.com could answer x.a.example.com, and this proof does not deny it
            var nxDomainNsec3WithoutNextCloserResponse = CreateMessage(
                "x.a.example.com",
                DnsQueryType.A,
                [],
                SignEach([closestEncloserNsec3, CreateNsec3("example.com", Decrement(HashNsec3("x.a.example.com")), Increment(HashNsec3("x.a.example.com")), flags: 0, [DnsQueryType.A, DnsQueryType.RRSIG]), wildcardDenialNsec3], exampleKey, exampleRsa, now),
                DnsResponseCode.NameError);

            // child.example.com is a signed delegation. The record of the parent zone at the delegation (NS and DS, no SOA)
            // knows nothing of the names of the child zone (RFC 6840 section 4.1), but canonical order puts them between its
            // owner and its next name, and the NSEC3 chain of the parent zone covers their hashes.
            var childDelegationNsec = CreateNsec("child.example.com", "d.example.com", [DnsQueryType.NS, DnsQueryType.DS, DnsQueryType.RRSIG, DnsQueryType.NSEC]);
            var childDelegationNsecSignature = CreateSignature([childDelegationNsec], DnsQueryType.NSEC, "example.com", exampleKey, exampleRsa, now);
            var childDelegationNsec3 = CreateNsec3("example.com", HashNsec3("child.example.com"), Increment(HashNsec3("child.example.com")), flags: 0, [DnsQueryType.NS, DnsQueryType.DS, DnsQueryType.RRSIG]);
            var childNameNsec3 = CreateNsec3("example.com", Decrement(HashNsec3("www.child.example.com")), Increment(HashNsec3("www.child.example.com")), flags: 0, [DnsQueryType.A, DnsQueryType.RRSIG]);
            var childWildcardNameNsec3 = CreateNsec3("example.com", Decrement(HashNsec3("*.child.example.com")), Increment(HashNsec3("*.child.example.com")), flags: 0, [DnsQueryType.A, DnsQueryType.RRSIG]);

            // The A record of *.child.example.com (Labels = 3) for www.child.example.com. Replayed when www.child.example.com
            // has data of its own, it needs the proof that the name does not exist, which only the child zone can give.
            var childWildcardA = CreateRecord(new DnsARecord { Address = IPAddress.Parse("192.0.2.95") }, "www.child.example.com", DnsQueryType.A);
            var childWildcardSignature = CreateSignature([childWildcardA], DnsQueryType.A, "child.example.com", childKey, childRsa, now, inceptionOffset: null, expirationOffset: null, labels: 3);

            var parentZoneDenialResponses = new Dictionary<ParentZoneDenial, DnsResponseMessage>
            {
                [ParentZoneDenial.NsecNameErrorBelowTheCut] = CreateMessage("www.child.example.com", DnsQueryType.A, [], [childDelegationNsec, childDelegationNsecSignature], DnsResponseCode.NameError),
                [ParentZoneDenial.NsecNoDataAtTheCut] = CreateMessage("child.example.com", DnsQueryType.A, [], [childDelegationNsec, childDelegationNsecSignature]),
                [ParentZoneDenial.Nsec3NameErrorBelowTheCut] = CreateMessage("www.child.example.com", DnsQueryType.A, [], SignEach([childDelegationNsec3, childNameNsec3, childWildcardNameNsec3], exampleKey, exampleRsa, now), DnsResponseCode.NameError),
                [ParentZoneDenial.Nsec3NoDataAtTheCut] = CreateSignedMessage("child.example.com", DnsQueryType.A, [childDelegationNsec3], exampleKey, exampleRsa, now),
                [ParentZoneDenial.NsecWildcardProof] = CreateMessage("www.child.example.com", DnsQueryType.A, [childWildcardA, childWildcardSignature], [childDelegationNsec, childDelegationNsecSignature]),
                [ParentZoneDenial.Nsec3WildcardProof] = CreateMessage("www.child.example.com", DnsQueryType.A, [childWildcardA, childWildcardSignature], SignEach([childNameNsec3], exampleKey, exampleRsa, now)),
            };

            // The record of the delegation still denies the names of the parent zone that follow it: childz.example.com is
            // not below child.example.com. The NSEC of the apex covers the wildcard *.example.com.
            var nxDomainBesideADelegationResponse = CreateMessage("childz.example.com", DnsQueryType.A, [], [childDelegationNsec, childDelegationNsecSignature, nxDomainWildcardNsec, nxDomainWildcardNsecSignature], DnsResponseCode.NameError);

            // The wildcard answer with its proof from the child zone: the NSEC of *.child.example.com covers www.child.example.com
            var childWildcardNsec = CreateNsec("*.child.example.com", "zzz.child.example.com", [DnsQueryType.A, DnsQueryType.RRSIG, DnsQueryType.NSEC]);
            var childWildcardNsecSignature = CreateSignature([childWildcardNsec], DnsQueryType.NSEC, "child.example.com", childKey, childRsa, now);
            var childWildcardAnswerResponse = CreateMessage("www.child.example.com", DnsQueryType.A, [childWildcardA, childWildcardSignature], [childWildcardNsec, childWildcardNsecSignature]);

            // The same proof with one more RRSIG, from the parent zone, that does not verify: the RRSIG of the zone of the
            // wildcard still proves the record
            var foreignChildWildcardNsecSignature = CreateSignature([childWildcardNsec], DnsQueryType.NSEC, "example.com", exampleKey, exampleRsa, now);
            foreignChildWildcardNsecSignature.Signature[0] ^= 0xFF;
            var childWildcardAnswerWithForeignRrsigResponse = CreateMessage("www.child.example.com", DnsQueryType.A, [childWildcardA, childWildcardSignature], [childWildcardNsec, childWildcardNsecSignature, foreignChildWildcardNsecSignature]);

            // old.example.com is a DNAME: it redirects the names below it, so its NSEC and NSEC3 do not deny them (RFC 6840
            // section 4.1), although the NSEC covers them in canonical order
            var dnameNsec = CreateNsec("old.example.com", "p.example.com", [DnsQueryType.DNAME, DnsQueryType.RRSIG, DnsQueryType.NSEC]);
            var dnameNsecSignature = CreateSignature([dnameNsec], DnsQueryType.NSEC, "example.com", exampleKey, exampleRsa, now);
            var nxDomainBelowDnameResponses = new Dictionary<DenialRecordType, DnsResponseMessage>
            {
                [DenialRecordType.Nsec] = CreateMessage("missing.old.example.com", DnsQueryType.A, [], [dnameNsec, dnameNsecSignature], DnsResponseCode.NameError),
                [DenialRecordType.Nsec3] = CreateMessage(
                    "missing.old.example.com",
                    DnsQueryType.A,
                    [],
                    SignEach(
                    [
                        CreateNsec3("example.com", HashNsec3("old.example.com"), Increment(HashNsec3("old.example.com")), flags: 0, [DnsQueryType.DNAME, DnsQueryType.RRSIG]),
                        CreateNsec3("example.com", Decrement(HashNsec3("missing.old.example.com")), Increment(HashNsec3("missing.old.example.com")), flags: 0, [DnsQueryType.A, DnsQueryType.RRSIG]),
                        CreateNsec3("example.com", Decrement(HashNsec3("*.old.example.com")), Increment(HashNsec3("*.old.example.com")), flags: 0, [DnsQueryType.A, DnsQueryType.RRSIG]),
                    ],
                    exampleKey,
                    exampleRsa,
                    now),
                    DnsResponseCode.NameError),
            };

            // *.example.com exists, so it answers the names of example.com that do not exist. Its NSEC covers foo.example.com
            // and matches the wildcard of the closest encloser; the NSEC3 matches the wildcard. Neither proves a NXDOMAIN.
            var nxDomainWithExistingWildcardResponses = new Dictionary<DenialRecordType, DnsResponseMessage>
            {
                [DenialRecordType.Nsec] = CreateMessage("foo.example.com", DnsQueryType.A, [], [wildcardOwnNsec, wildcardOwnNsecSignature], DnsResponseCode.NameError),
                [DenialRecordType.Nsec3] = CreateMessage(
                    "missing3.example.com",
                    DnsQueryType.A,
                    [],
                    SignEach(
                    [
                        closestEncloserNsec3,
                        CreateNsec3("example.com", Decrement(HashNsec3("missing3.example.com")), Increment(HashNsec3("missing3.example.com")), flags: 0, [DnsQueryType.A, DnsQueryType.RRSIG]),
                        CreateNsec3("example.com", HashNsec3("*.example.com"), Increment(HashNsec3("*.example.com")), flags: 0, [DnsQueryType.TXT, DnsQueryType.RRSIG]),
                    ],
                    exampleKey,
                    exampleRsa,
                    now),
                    DnsResponseCode.NameError),
            };

            // A correctly signed RRset for a name nobody asked about.
            var unrelatedAnswerResponse = CreateMessage("bank.example.com", DnsQueryType.A, [a, aSignature]);

            return new(responses, [trustAnchor], timeProvider)
            {
                PositiveAResponse = positiveAResponse,
                CnameResponse = cnameResponse,
                NxDomainResponse = nxDomainResponse,
                NoDataResponse = noDataResponse,
                InsecureUnsignedResponse = insecureUnsignedResponse,
                ExpiredSignatureResponse = expiredSignatureResponse,
                CrossZoneSignedResponse = crossZoneSignedResponse,
                UnsupportedAlgorithmResponse = unsupportedAlgorithmResponse,
                NxDomainMissingWildcardDenialResponse = nxDomainMissingWildcardDenialResponse,
                CrossZoneDenialResponse = crossZoneDenialResponse,
                TamperedSignatureResponse = tamperedSignatureResponse,
                NotYetValidSignatureResponse = notYetValidSignatureResponse,
                WrongKeyTagResponse = wrongKeyTagResponse,
                StrippedSignatureResponse = strippedSignatureResponse,
                WildcardWithoutDenialResponse = wildcardWithoutDenialResponse,
                WildcardWithoutDenialWithInvalidRrsigResponse = wildcardWithoutDenialWithInvalidRrsigResponse,
                WildcardWithoutDenialWithForeignRrsigResponse = wildcardWithoutDenialWithForeignRrsigResponse,
                WildcardAnswerNsecWithInvalidRrsigResponse = wildcardAnswerNsecWithInvalidRrsigResponse,
                LabelsAboveOwnerResponse = labelsAboveOwnerResponse,
                UnrelatedAnswerResponse = unrelatedAnswerResponse,
                NonApexSignerResponse = nonApexSignerResponse,
                NoDataWithoutDenialResponse = noDataWithoutDenialResponse,
                NxDomainWithoutDenialResponse = nxDomainWithoutDenialResponse,
                Nsec3InsecureDelegationResponse = nsec3InsecureDelegationResponse,
                Nsec3OptOutInsecureDelegationResponse = nsec3OptOutInsecureDelegationResponse,
                InsecureDnameResponse = insecureDnameResponse,
                ExtraOwnerResponse = extraOwnerResponse,
                ExtraClassResponse = extraClassResponse,
                OtherClassFirstResponse = otherClassFirstResponse,
                NxDomainWithAnswerResponse = nxDomainWithAnswerResponse,
                NxDomainAfterCnameResponse = nxDomainAfterCnameResponse,
                SignedDnameResponse = signedDnameResponse,
                DnameWithoutCnameResponse = dnameWithoutCnameResponse,
                ForgedSynthesizedCnameResponse = forgedSynthesizedCnameResponse,
                NxDomainAfterDnameResponse = nxDomainAfterDnameResponse,
                CnameNoDataResponse = cnameNoDataResponse,
                CnameNoDataWithoutDenialResponse = cnameNoDataWithoutDenialResponse,
                CnameToExistingDataResponse = cnameToExistingDataResponse,
                WildcardNoDataNsecResponse = wildcardNoDataNsecResponse,
                CnameToWildcardNoDataResponse = cnameToWildcardNoDataResponse,
                WildcardNoDataForExistingTypeResponse = wildcardNoDataForExistingTypeResponse,
                WildcardNoDataRfcLabelsResponse = wildcardNoDataRfcLabelsResponse,
                MovedWildcardNsecNoDataResponse = movedWildcardNsecNoDataResponse,
                MovedWildcardNsecDelegationResponse = movedWildcardNsecDelegationResponse,
                WildcardNoDataNsec3Response = wildcardNoDataNsec3Response,
                WildcardNoDataNsec3WithoutNextCloserResponse = wildcardNoDataNsec3WithoutNextCloserResponse,
                WildcardAnswerNsecResponse = wildcardAnswerNsecResponse,
                WildcardAnswerWrongClosestEncloserNsecResponse = wildcardAnswerWrongClosestEncloserNsecResponse,
                WildcardAnswerNsec3Response = wildcardAnswerNsec3Response,
                WildcardAnswerWithoutNextCloserNsec3Response = wildcardAnswerWithoutNextCloserNsec3Response,
                NxDomainNsec3Response = nxDomainNsec3Response,
                NxDomainNsec3WithoutNextCloserResponse = nxDomainNsec3WithoutNextCloserResponse,
                ParentZoneDenialResponses = parentZoneDenialResponses,
                NxDomainBesideADelegationResponse = nxDomainBesideADelegationResponse,
                ChildWildcardAnswerResponse = childWildcardAnswerResponse,
                ChildWildcardAnswerWithForeignRrsigResponse = childWildcardAnswerWithForeignRrsigResponse,
                NxDomainBelowDnameResponses = nxDomainBelowDnameResponses,
                NxDomainWithExistingWildcardResponses = nxDomainWithExistingWildcardResponses,
            };
        }

        public async Task<DnssecValidationResult> ValidateAsync(DnsResponseMessage response)
        {
            var validator = new DnssecValidator(ResolveAsync, TrustAnchors, TimeProvider, ednsUdpPayloadSize: 1232);
            return await validator.ValidateAsync(response, CancellationToken.None);
        }

        private Task<DnsResponseMessage> ResolveAsync(DnsQueryMessage query, CancellationToken cancellationToken)
        {
            var question = query.Questions[0];
            var key = new QueryKey(DnssecCanonicalizer.ToDisplayName(question.Name), question.Type);
            return Task.FromResult(Responses[key]);
        }
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _utcNow;

        public FixedTimeProvider(DateTimeOffset utcNow)
        {
            _utcNow = utcNow;
        }

        public override DateTimeOffset GetUtcNow()
        {
            return _utcNow;
        }
    }

    private readonly record struct QueryKey(string Name, DnsQueryType Type);

    private static DnsDnskeyRecord CreateDnskey(string name, RSA rsa)
    {
        return CreateRecord(
            new DnsDnskeyRecord
            {
                Flags = 257,
                Protocol = 3,
                Algorithm = 8,
                PublicKey = ExportDnskeyPublicKey(rsa),
            },
            name,
            DnsQueryType.DNSKEY);
    }

    private static byte[] ExportDnskeyPublicKey(RSA rsa)
    {
        var parameters = rsa.ExportParameters(includePrivateParameters: false);
        var exponent = parameters.Exponent!;
        var modulus = parameters.Modulus!;
        var lengthPrefix = exponent.Length < 256
            ? new[] { (byte)exponent.Length }
            : [0, (byte)(exponent.Length >> 8), (byte)exponent.Length];

        return [.. lengthPrefix, .. exponent, .. modulus];
    }

    private static DnsDsRecord CreateDs(string name, DnsDnskeyRecord key)
    {
        return CreateRecord(
            new DnsDsRecord
            {
                KeyTag = DnssecCanonicalizer.ComputeKeyTag(key),
                Algorithm = key.Algorithm,
                DigestType = 2,
                Digest = DnssecCanonicalizer.ComputeDigest(name, key, digestType: 2),
            },
            name,
            DnsQueryType.DS);
    }

    private static DnsNsecRecord CreateNsec(string name, string nextName, IReadOnlyList<DnsQueryType> types)
    {
        return CreateRecord(
            new DnsNsecRecord
            {
                NextDomainName = nextName,
                TypeBitMaps = types,
            },
            name,
            DnsQueryType.NSEC);
    }

    private static DnsRrsigRecord CreateSignature(
        IReadOnlyList<DnsRecord> rrset,
        DnsQueryType typeCovered,
        string signerName,
        DnsDnskeyRecord signerKey,
        RSA signerRsa,
        DateTimeOffset now,
        TimeSpan? inceptionOffset = null,
        TimeSpan? expirationOffset = null,
        byte? labels = null)
    {
        var signature = CreateRecord(
            new DnsRrsigRecord
            {
                TypeCovered = typeCovered,
                Algorithm = signerKey.Algorithm,
                Labels = labels ?? (byte)DnssecCanonicalizer.CountLabels(rrset[0].Name),
                OriginalTtl = rrset[0].TimeToLive,
                SignatureExpiration = checked((uint)now.Add(expirationOffset ?? TimeSpan.FromHours(1)).ToUnixTimeSeconds()),
                SignatureInception = checked((uint)now.Add(inceptionOffset ?? TimeSpan.FromHours(-1)).ToUnixTimeSeconds()),
                KeyTag = DnssecCanonicalizer.ComputeKeyTag(signerKey),
                SignerName = signerName,
            },
            rrset[0].Name,
            DnsQueryType.RRSIG);

        signature.Signature = signerRsa.SignData(DnssecCanonicalizer.GetSignedData(rrset, signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return signature;
    }

    /// <summary>Copies an RRSIG so a test can corrupt one field without disturbing the fixture's other responses.</summary>
    private static DnsRrsigRecord CloneSignature(DnsRrsigRecord signature)
    {
        return CreateRecord(
            new DnsRrsigRecord
            {
                TypeCovered = signature.TypeCovered,
                Algorithm = signature.Algorithm,
                Labels = signature.Labels,
                OriginalTtl = signature.OriginalTtl,
                SignatureExpiration = signature.SignatureExpiration,
                SignatureInception = signature.SignatureInception,
                KeyTag = signature.KeyTag,
                SignerName = signature.SignerName,
                Signature = signature.Signature.ToArray(),
            },
            signature.Name,
            DnsQueryType.RRSIG);
    }

    private static DnsRrsigRecord CreateUnsupportedSignature(DnsRecord record, DnsDnskeyRecord signerKey, DateTimeOffset now)
    {
        return CreateRecord(
            new DnsRrsigRecord
            {
                TypeCovered = record.RecordType,
                Algorithm = 12, // ECC-GOST, which the validator does not support
                Labels = (byte)DnssecCanonicalizer.CountLabels(record.Name),
                OriginalTtl = record.TimeToLive,
                SignatureExpiration = checked((uint)now.AddHours(1).ToUnixTimeSeconds()),
                SignatureInception = checked((uint)now.AddHours(-1).ToUnixTimeSeconds()),
                KeyTag = DnssecCanonicalizer.ComputeKeyTag(signerKey),
                SignerName = "example.com",
                Signature = [1, 2, 3],
            },
            record.Name,
            DnsQueryType.RRSIG);
    }

    private static DnsResponseMessage CreateSignedMessage(string questionName, DnsQueryType questionType, IReadOnlyList<DnsRecord> authorities, DnsDnskeyRecord signerKey, RSA signerRsa, DateTimeOffset now)
    {
        return CreateMessage(questionName, questionType, [], SignEach(authorities, signerKey, signerRsa, now));
    }

    private static DnsRecord[] SignEach(IReadOnlyList<DnsRecord> records, DnsDnskeyRecord signerKey, RSA signerRsa, DateTimeOffset now)
    {
        var signedRecords = new List<DnsRecord>();
        foreach (var record in records)
        {
            signedRecords.Add(record);
            signedRecords.Add(CreateSignature([record], record.RecordType, signerKey.Name, signerKey, signerRsa, now));
        }

        return signedRecords.ToArray();
    }

    private static DnsNsec3Record CreateNsec3(string zoneName, byte[] ownerHash, byte[] nextHash, byte flags, IReadOnlyList<DnsQueryType> types)
    {
        return CreateRecord(
            new DnsNsec3Record
            {
                HashAlgorithm = 1,
                Flags = flags,
                NextHashedOwnerName = nextHash,
                TypeBitMaps = types,
            },
            ToBase32Hex(ownerHash) + "." + zoneName,
            DnsQueryType.NSEC3);
    }

    private static byte[] HashNsec3(string name) => DnssecCanonicalizer.ComputeNsec3Hash(name, new DnsNsec3Record { HashAlgorithm = 1 });

    private static byte[] Increment(byte[] value)
    {
        var result = value.ToArray();
        for (var i = result.Length - 1; i >= 0; i--)
        {
            result[i]++;
            if (result[i] is not 0)
                break;
        }

        return result;
    }

    private static byte[] Decrement(byte[] value)
    {
        var result = value.ToArray();
        for (var i = result.Length - 1; i >= 0; i--)
        {
            result[i]--;
            if (result[i] is not 0xFF)
                break;
        }

        return result;
    }

    private static string ToBase32Hex(byte[] value)
    {
        const string Alphabet = "0123456789abcdefghijklmnopqrstuv";
        var result = new StringBuilder();
        var buffer = 0;
        var bits = 0;
        foreach (var b in value)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                result.Append(Alphabet[(buffer >> (bits - 5)) & 0x1F]);
                bits -= 5;
            }

            buffer &= (1 << bits) - 1;
        }

        if (bits > 0)
        {
            result.Append(Alphabet[(buffer << (5 - bits)) & 0x1F]);
        }

        return result.ToString();
    }

    private static DnsResponseMessage CreateMessage(
        string questionName,
        DnsQueryType questionType,
        IReadOnlyList<DnsRecord> answers,
        DnsRecord[]? authorities = null,
        DnsResponseCode responseCode = DnsResponseCode.NoError)
    {
        authorities ??= [];
        var header = new DnsResponseHeader
        {
            Id = 1,
            IsResponse = true,
            RecursionDesired = true,
            RecursionAvailable = true,
            ResponseCode = responseCode,
            QuestionCount = 1,
            AnswerCount = (ushort)answers.Count,
            AuthorityCount = (ushort)authorities.Length,
        };

        return new(header)
        {
            Questions = [new DnsQuestion(questionName, questionType)],
            Answers = answers,
            Authorities = authorities,
        };
    }

    private static T CreateRecord<T>(T record, string name, DnsQueryType type)
        where T : DnsRecord
    {
        record.Name = DnssecCanonicalizer.ToDisplayName(name);
        record.RecordType = type;
        record.RecordClass = DnsQueryClass.IN;
        record.TimeToLive = 3600;
        return record;
    }
}
