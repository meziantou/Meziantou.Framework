using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.DnsClient.Internal;
using Meziantou.Framework.DnsClient.Protocol;
using Meziantou.Framework.DnsClient.Query;
using Meziantou.Framework.DnsClient.Response;
using Meziantou.Framework.DnsClient.Response.Records;
using Meziantou.Framework.DnsClient.Transport;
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

    // From inputs of the dns-client-dnssec and dns-client-dnssec-signed fuzz targets. The DNAME record of the root rewrites
    // a name into a longer one forever.
    [Theory]
    [InlineData(@"ali\000o", "Www.a")]
    [InlineData("ali", @"\192.a\000b\.c.0123456789012345678901234567890123456789012345678901234567890")]
    public async Task ValidateAsync_FuzzedDnameChainCompletes(string questionName, string dnameTarget)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(0x6955b900);
        var response = CreateMessage(
            questionName,
            DnsQueryType.A,
            [
                CreateRecord(new DnsDnameRecord { Target = dnameTarget }, ".", DnsQueryType.DNAME),
                CreateRecord(new DnsCnameRecord { CanonicalName = "." }, "other", DnsQueryType.CNAME),
            ]);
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
    public async Task ValidateAsync_BogusWhenAnswerContainsAnOptRecord()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.OptInAnswerResponse);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidData && issue.RecordType is DnsQueryType.OPT);
    }

    [Fact]
    public async Task ValidateAsync_SecureWhenAdditionalSectionContainsAnOptRecord()
    {
        var fixture = DnssecTestFixture.Create();
        var result = await fixture.ValidateAsync(fixture.OptInAdditionalResponse);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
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

    [Fact]
    public async Task ValidateAsync_SecureWhenAnotherKeyOfTheZoneHasTheSameKeyTag()
    {
        using var zones = new SignedZones(".", "example");
        zones.SetKeys("example", [.. CreateKeysWithSameTag(zones.GetKey("example"), 1), zones.GetKey("example")]);

        var validator = zones.CreateValidator();
        var result = await validator.ValidateAsync(zones.CreateSignedAddressResponse("www.example", "example"), XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
        Assert.Equal(5, validator.SignatureChecks); // One for each RRset (DNSKEY, DS, DNSKEY, A), and one more for the other key
    }

    [Theory]
    [InlineData(3, DnssecValidationStatus.Secure)]
    [InlineData(4, DnssecValidationStatus.Indeterminate)]
    public async Task ValidateAsync_LimitsTheKeysTriedForOneSignature(int otherKeyCount, DnssecValidationStatus expectedStatus)
    {
        using var zones = new SignedZones(".", "example");
        zones.SetKeys("example", [.. CreateKeysWithSameTag(zones.GetKey("example"), otherKeyCount), zones.GetKey("example")]);

        var result = await zones.CreateValidator().ValidateAsync(zones.CreateSignedAddressResponse("www.example", "example"), XunitCancellationToken);

        Assert.Equal(expectedStatus, result.Status);
        if (expectedStatus is not DnssecValidationStatus.Secure)
        {
            Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.ValidationLimitExceeded);
        }
    }

    [Theory]
    [InlineData(100, 100)]
    [InlineData(1, 1000)]
    public async Task ValidateAsync_LimitsTheFailedSignatureChecks(int otherKeyCount, int signatureCount)
    {
        using var zones = new SignedZones(".", "example");
        zones.SetKeys("example", [.. CreateKeysWithSameTag(zones.GetKey("example"), otherKeyCount), zones.GetKey("example")]);

        var record = CreateAddress("www.example");
        var signature = zones.Sign("example", [record]);
        var signatures = Enumerable.Range(0, signatureCount).Select(i =>
        {
            var copy = CloneSignature(signature);
            BinaryPrimitives.WriteInt32BigEndian(copy.Signature, i);
            return copy;
        });

        var validator = zones.CreateValidator();
        var result = await validator.ValidateAsync(CreateMessage("www.example", DnsQueryType.A, [record, .. signatures]), XunitCancellationToken);

        Assert.NotEqual(DnssecValidationStatus.Secure, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.ValidationLimitExceeded);
        Assert.Equal(3 + DnssecValidator.MaxFailedSignatureChecks, validator.SignatureChecks);

        // The signed data is not built for the signatures that are not checked, and the records are converted once: the DS
        // and DNSKEY RRsets of the chain, and the one of the answer
        Assert.True(validator.SignedDataBuilds <= validator.SignatureChecks);
        Assert.Equal(4, validator.CanonicalizedRrsets);
        Assert.True(result.Issues.Count <= DnssecValidator.MaxFailedSignatureChecks + 1);
    }

    [Fact]
    public async Task ValidateAsync_DoesNotReadTheRecordsOfTheRrsetsAfterTheLimit()
    {
        using var zones = new SignedZones(".", "example");
        var records = Enumerable.Range(0, 100).SelectMany(i =>
        {
            var record = CreateNsec(string.Create(CultureInfo.InvariantCulture, $"a{i:000}.example"), string.Create(CultureInfo.InvariantCulture, $"a{i:000}b.example"), [DnsQueryType.A]);
            var signature = zones.Sign("example", [record]);
            signature.Signature[0] ^= 1;
            return new DnsRecord[] { record, signature };
        });

        var validator = zones.CreateValidator();
        var result = await validator.ValidateAsync(CreateMessage("www.example", DnsQueryType.A, [], [.. records]), XunitCancellationToken);

        Assert.NotEqual(DnssecValidationStatus.Secure, result.Status);
        Assert.Equal(3 + DnssecValidator.MaxFailedSignatureChecks, validator.CanonicalizedRrsets);
    }

    [Fact]
    public async Task ValidateAsync_LimitsTheValidSignatureChecks()
    {
        using var zones = new SignedZones(".", "example");
        var nsecRecords = Enumerable.Range(0, 200).Select(i => CreateNsec(string.Create(CultureInfo.InvariantCulture, $"a{i:000}.example"), string.Create(CultureInfo.InvariantCulture, $"a{i:000}b.example"), [DnsQueryType.A])).ToArray();

        var validator = zones.CreateValidator();
        var result = await validator.ValidateAsync(CreateMessage("www.example", DnsQueryType.A, [], zones.SignEach("example", nsecRecords)), XunitCancellationToken);

        Assert.NotEqual(DnssecValidationStatus.Secure, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.ValidationLimitExceeded);
        Assert.Equal(DnssecValidator.MaxSignatureChecks, validator.SignatureChecks);
    }

    [Fact]
    public async Task ValidateAsync_ChecksOneValidSignatureForEachRrset()
    {
        using var zones = new SignedZones(".", "example");
        var record = CreateAddress("www.example");

        var validator = zones.CreateValidator();
        var result = await validator.ValidateAsync(CreateMessage("www.example", DnsQueryType.A, [record, .. Enumerable.Range(0, 200).Select(_ => zones.Sign("example", [record]))]), XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
        Assert.Equal(4, validator.SignatureChecks);
    }

    [Fact]
    public async Task ValidateAsync_ObservesTheCancellationTokenBeforeEachSignatureCheck()
    {
        using var zones = new SignedZones(".", "example");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
        zones.BeforeResponse = (query, _) =>
        {
            if (query is { Name: "example", Type: DnsQueryType.DNSKEY })
            {
                cts.Cancel();
            }

            return Task.CompletedTask;
        };

        var validator = zones.CreateValidator();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => validator.ValidateAsync(zones.CreateSignedAddressResponse("www.example", "example"), cts.Token));
        Assert.Equal(2, validator.SignatureChecks);
    }

    [Theory]
    [InlineData(4096, 3, DnssecSignatureVerificationStatus.Invalid)]
    [InlineData(4104, 3, DnssecSignatureVerificationStatus.InvalidKey)]
    [InlineData(65536, 3, DnssecSignatureVerificationStatus.InvalidKey)]
    [InlineData(2048, 8, DnssecSignatureVerificationStatus.Invalid)]
    [InlineData(2048, 9, DnssecSignatureVerificationStatus.InvalidKey)]
    public void VerifySignature_LimitsTheSizeOfTheRsaKeys(int modulusBits, int exponentLength, int expectedStatus)
    {
        var modulus = new byte[modulusBits / 8];
        modulus.AsSpan().Fill(0xFF);
        var exponent = new byte[exponentLength];
        exponent[0] = 1;
        exponent[^1] = 1;
        var key = new DnsDnskeyRecord { Flags = 257, Protocol = 3, Algorithm = 8, PublicKey = [(byte)exponentLength, .. exponent, .. modulus] };

        Assert.Equal((DnssecSignatureVerificationStatus)expectedStatus, DnssecCrypto.VerifySignature(key, [1, 2, 3], new byte[modulus.Length]));
    }

    [Theory]
    [InlineData(13, 64)]
    [InlineData(14, 96)]
    public void VerifySignature_EcdsaKeyThatIsNotOnTheCurve_IsAnInvalidKey(byte algorithm, int keyLength)
    {
        var publicKey = new byte[keyLength];
        publicKey[^1] = 1;
        var key = new DnsDnskeyRecord { Flags = 257, Protocol = 3, Algorithm = algorithm, PublicKey = publicKey };

        Assert.Equal(DnssecSignatureVerificationStatus.InvalidKey, DnssecCrypto.VerifySignature(key, [1, 2, 3], new byte[keyLength]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(50)]
    public async Task ValidateAsync_Nsec3HashesEachNameOnce(ushort iterations)
    {
        using var zones = new SignedZones(".", "example");
        var name = string.Concat(Enumerable.Repeat("a.", 110)) + "example";
        var records = CreateNsec3NameError("example", nextCloser: "a.example", iterations, salt: [1, 2, 3], otherRecordCount: DnssecValidator.MaxNsec3Records - 3);

        var validator = zones.CreateValidator();
        var result = await validator.ValidateAsync(CreateMessage(name, DnsQueryType.A, [], zones.SignEach("example", records), DnsResponseCode.NameError), XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
        Assert.True(validator.Nsec3HashComputations <= 112, $"{validator.Nsec3HashComputations} hashes for a name of 111 labels and its wildcard"); // The name itself is not hashed
    }

    [Fact]
    public async Task ValidateAsync_LimitsTheNsec3RecordsOfAResponse()
    {
        using var zones = new SignedZones(".", "example");
        var records = CreateNsec3NameError("example", nextCloser: "www.example", iterations: 0, salt: [], otherRecordCount: DnssecValidator.MaxNsec3Records - 2);

        var validator = zones.CreateValidator();
        var result = await validator.ValidateAsync(CreateMessage("www.example", DnsQueryType.A, [], zones.SignEach("example", records), DnsResponseCode.NameError), XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Indeterminate, result.Status);
        Assert.Equal(DnssecValidationIssueCode.ValidationLimitExceeded, Assert.Single(result.Issues).Code);
        Assert.Equal(0, validator.SignatureChecks);
        Assert.Equal(0, validator.Nsec3HashComputations);
    }

    // RFC 9276 section 3.2: the zone is treated as unsigned, but only when the signature proves that the zone chose this
    // number of iterations
    [Theory]
    [InlineData(false, DnssecValidationStatus.Insecure)]
    [InlineData(true, DnssecValidationStatus.Bogus)]
    public async Task ValidateAsync_Nsec3WithTooManyIterations(bool tamperSignature, DnssecValidationStatus expectedStatus)
    {
        using var zones = new SignedZones(".", "example");
        var records = zones.SignEach("example", CreateNsec3NameError("example", nextCloser: "www.example", DnssecCanonicalizer.MaxNsec3Iterations + 1, salt: []));
        if (tamperSignature)
        {
            records.OfType<DnsRrsigRecord>().First().Signature[0] ^= 1;
        }

        zones.SetResponse(CreateMessage("www.example", DnsQueryType.DS, [], records, DnsResponseCode.NameError));
        var validator = zones.CreateValidator();
        var result = await validator.ValidateAsync(CreateMessage("www.example", DnsQueryType.A, [], records, DnsResponseCode.NameError), XunitCancellationToken);

        Assert.Equal(expectedStatus, result.Status);
        Assert.Equal(!tamperSignature, result.Issues.Any(issue => issue.Code is DnssecValidationIssueCode.UnsupportedNsec3Iterations));
        Assert.Equal(0, validator.Nsec3HashComputations);
    }

    [Theory]
    [InlineData(1, DnssecValidationStatus.Insecure)]
    [InlineData(2, DnssecValidationStatus.Bogus)] // An unknown hash algorithm
    public async Task ValidateAsync_NoDataAtTheApexWithTooManyNsec3Iterations(byte hashAlgorithm, DnssecValidationStatus expectedStatus)
    {
        using var zones = new SignedZones(".", "example");
        var record = CreateNsec3NameError("example", nextCloser: "www.example", DnssecCanonicalizer.MaxNsec3Iterations + 1, salt: [])[0];
        record.HashAlgorithm = hashAlgorithm;

        var result = await zones.CreateValidator().ValidateAsync(CreateMessage("example", DnsQueryType.TXT, [], zones.SignEach("example", record)), XunitCancellationToken);

        Assert.Equal(expectedStatus, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_TheNsec3IterationsOfAParentZoneDoNotMakeAChildZoneUnsigned()
    {
        using var zones = new SignedZones(".", "example", "sub.example");
        zones.SetResponse(CreateMessage("www.sub.example", DnsQueryType.DS, [], zones.SignEach("sub.example", CreateNsec("www.sub.example", "sub.example", [DnsQueryType.A]))));
        var records = zones.SignEach("example", CreateNsec3NameError("example", nextCloser: "sub.example", DnssecCanonicalizer.MaxNsec3Iterations + 1, salt: []));

        var result = await zones.CreateValidator().ValidateAsync(CreateMessage("www.sub.example", DnsQueryType.A, [], records, DnsResponseCode.NameError), XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Equal(DnssecValidationIssueCode.InvalidDenialProof, Assert.Single(result.Issues).Code);
    }

    [Fact]
    public async Task ValidateAsync_NameErrorWithNsec3OptOutIsInsecure()
    {
        using var zones = new SignedZones(".", "example");
        var records = CreateNsec3NameError("example", nextCloser: "www.example", iterations: 0, salt: []);
        foreach (var record in records)
        {
            record.Flags = 1;
        }

        var result = await zones.CreateValidator().ValidateAsync(CreateMessage("www.example", DnsQueryType.A, [], zones.SignEach("example", records), DnsResponseCode.NameError), XunitCancellationToken);
        Assert.Equal(DnssecValidationStatus.Insecure, result.Status);
        Assert.Equal(DnssecValidationIssueCode.Nsec3OptOut, Assert.Single(result.Issues).Code);

        // The proof must be complete: without the record that covers the name, or the one that covers the wildcard, it is not valid
        foreach (var missingIndex in new[] { 0, 1, 2 })
        {
            var incompleteRecords = records.Where((_, index) => index != missingIndex).ToArray();
            result = await zones.CreateValidator().ValidateAsync(CreateMessage("www.example", DnsQueryType.A, [], zones.SignEach("example", incompleteRecords), DnsResponseCode.NameError), XunitCancellationToken);
            Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        }
    }

    // RFC 5155 sections 8.6 and 9.2: the zone does not tell whether an unsigned delegation is in an Opt-Out span
    [Theory]
    [InlineData(DnsResponseCode.NameError, 1, DnssecValidationStatus.Insecure)]
    [InlineData(DnsResponseCode.NameError, 0, DnssecValidationStatus.Secure)]
    [InlineData(DnsResponseCode.NoError, 1, DnssecValidationStatus.Insecure)]
    [InlineData(DnsResponseCode.NoError, 0, DnssecValidationStatus.Bogus)]
    public async Task ValidateAsync_DsQuestionWithNsec3OptOut(DnsResponseCode responseCode, byte flags, DnssecValidationStatus expectedStatus)
    {
        using var zones = new SignedZones(".", "example");
        var records = CreateNsec3NameError("example", nextCloser: "unsigned.example", iterations: 0, salt: []);
        foreach (var record in records)
        {
            record.Flags = flags;
        }

        var result = await zones.CreateValidator().ValidateAsync(CreateMessage("unsigned.example", DnsQueryType.DS, [], zones.SignEach("example", records), responseCode), XunitCancellationToken);

        Assert.Equal(expectedStatus, result.Status);
        Assert.Equal(expectedStatus is DnssecValidationStatus.Insecure, result.Issues.Any(issue => issue.Code is DnssecValidationIssueCode.Nsec3OptOut));

        // Without the record of the closest encloser, the record that covers the name proves nothing
        result = await zones.CreateValidator().ValidateAsync(CreateMessage("unsigned.example", DnsQueryType.DS, [], zones.SignEach("example", records[1..]), responseCode), XunitCancellationToken);
        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
    }

    // The DS record of a zone is in its parent zone, so the records of the zone itself do not prove its absence
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidateAsync_TheApexOfAZoneDoesNotProveTheAbsenceOfItsDsRecord(bool useNsec3)
    {
        using var zones = new SignedZones(".", "example");
        DnsRecord apex = useNsec3
            ? CreateNsec3NameError("example", nextCloser: "www.example", iterations: 0, salt: [])[0]
            : CreateNsec("example", "www.example", [DnsQueryType.NS, DnsQueryType.SOA, DnsQueryType.RRSIG, DnsQueryType.NSEC, DnsQueryType.DNSKEY]);

        // The same record proves the absence of the other types
        var result = await zones.CreateValidator().ValidateAsync(CreateMessage("example", DnsQueryType.TXT, [], zones.SignEach("example", apex)), XunitCancellationToken);
        Assert.Equal(DnssecValidationStatus.Secure, result.Status);

        result = await zones.CreateValidator().ValidateAsync(CreateMessage("example", DnsQueryType.DS, [], zones.SignEach("example", apex)), XunitCancellationToken);
        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Equal(DnssecValidationIssueCode.InvalidDenialProof, Assert.Single(result.Issues).Code);
    }

    [Theory]
    [InlineData("unsigned", DnsQueryType.NS)]
    [InlineData(".", DnsQueryType.SOA)] // The root has no parent zone
    public async Task ValidateAsync_TheParentZoneProvesTheAbsenceOfADsRecord(string name, DnsQueryType type)
    {
        using var zones = new SignedZones(".");

        var result = await zones.CreateValidator().ValidateAsync(CreateMessage(name, DnsQueryType.DS, [], zones.SignEach(".", CreateNsec(name, "z", [DnsQueryType.NS, type]))), XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Theory]
    [InlineData(MixedZonesDenial.Nsec3NameError, 0)]
    [InlineData(MixedZonesDenial.Nsec3NameError, 1)]
    [InlineData(MixedZonesDenial.NsecNameErrorWithNsec3Wildcard, 0)]
    [InlineData(MixedZonesDenial.NsecNameErrorWithNsec3Wildcard, 1)]
    [InlineData(MixedZonesDenial.Nsec3WildcardNoData, 0)]
    [InlineData(MixedZonesDenial.Nsec3WildcardNoData, 1)]
    public async Task ValidateAsync_BogusWhenTheProofMixesTheRecordsOfTwoZones(MixedZonesDenial denial, byte parentFlags)
    {
        // The hash of any name is in a gap of the NSEC3 chain of the parent zone, which says nothing of the child zone
        using var zones = new SignedZones(".", "example", "sub.example");
        var apex = CreateNsec3("sub.example", HashNsec3("sub.example"), Increment(HashNsec3("sub.example")), flags: 0, [DnsQueryType.SOA, DnsQueryType.NS]);
        DnsRecord[] childRecords = denial switch
        {
            MixedZonesDenial.Nsec3NameError => [apex],
            MixedZonesDenial.Nsec3WildcardNoData => [apex, CreateNsec3("sub.example", HashNsec3("*.sub.example"), Increment(HashNsec3("*.sub.example")), flags: 0, [DnsQueryType.TXT])],
            _ => [CreateNsec("a.sub.example", "z.sub.example", [DnsQueryType.A])],
        };
        var parentRecords = new[] { "www.sub.example", "*.sub.example" }.Select(name => CreateNsec3("example", Decrement(HashNsec3(name)), Increment(HashNsec3(name)), parentFlags, [DnsQueryType.A]));
        var responseCode = denial is MixedZonesDenial.Nsec3WildcardNoData ? DnsResponseCode.NoError : DnsResponseCode.NameError;

        var message = CreateMessage("www.sub.example", DnsQueryType.A, [], [.. zones.SignEach("sub.example", childRecords), .. zones.SignEach("example", parentRecords)], responseCode);
        var result = await zones.CreateValidator().ValidateAsync(message, XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Equal(DnssecValidationIssueCode.InvalidDenialProof, Assert.Single(result.Issues).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ValidateAsync_SecureWhenOneZoneProvesTheDenialAndTheResponseHasRecordsOfAnotherZone(bool childZoneFirst)
    {
        using var zones = new SignedZones(".", "example", "sub.example");
        var childRecords = zones.SignEach("sub.example", CreateNsec3NameError("sub.example", nextCloser: "www.sub.example", iterations: 0, salt: []));
        var parentRecords = zones.SignEach("example", CreateNsec3("example", HashNsec3("example"), Increment(HashNsec3("example")), flags: 1, [DnsQueryType.SOA, DnsQueryType.NS]));

        var message = CreateMessage("www.sub.example", DnsQueryType.A, [], childZoneFirst ? [.. childRecords, .. parentRecords] : [.. parentRecords, .. childRecords], DnsResponseCode.NameError);
        var result = await zones.CreateValidator().ValidateAsync(message, XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_BogusWhenTheOwnerOfTheNsec3RecordsIsNotTheZoneThatSignedThem()
    {
        using var zones = new SignedZones(".", "example");
        var records = zones.SignEach("example", CreateNsec3NameError("sub.example", nextCloser: "www.sub.example", iterations: 0, salt: []));

        var result = await zones.CreateValidator().ValidateAsync(CreateMessage("www.sub.example", DnsQueryType.A, [], records, DnsResponseCode.NameError), XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Equal(DnssecValidationIssueCode.InvalidDenialProof, Assert.Single(result.Issues).Code);
    }

    [Fact]
    public async Task ValidateAsync_Nsec3OptOutDoesNotHideASignedDelegation()
    {
        // The signed delegation has an NSEC3 record, even with Opt-Out, so no record covers its name
        using var zones = new SignedZones(".", "example", "signed.example");
        var records = CreateNsec3NameError("example", nextCloser: "signed.example", iterations: 0, salt: []);
        var parameters = new DnsNsec3Record { HashAlgorithm = 1, Salt = [] };
        var hash = DnssecCanonicalizer.ComputeNsec3Hash("signed.example", parameters);
        records[1] = CreateNsec3("example", Decrement(hash), hash, flags: 1, [DnsQueryType.A]);
        records[1].Salt = [];

        var result = await zones.CreateValidator().ValidateAsync(CreateMessage("www.signed.example", DnsQueryType.A, [], zones.SignEach("example", records), DnsResponseCode.NameError), XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
    }

    [Theory]
    [InlineData(1, DnssecValidationStatus.Insecure)]
    [InlineData(0, DnssecValidationStatus.Secure)]
    public async Task ValidateAsync_WildcardAnswerWithNsec3OptOut(byte flags, DnssecValidationStatus expectedStatus)
    {
        using var zones = new SignedZones(".", "example");
        var answer = CreateAddress("*.example");
        var signature = zones.Sign("example", [answer]);
        answer.Name = "www.example";
        signature.Name = "www.example";
        var nextCloser = CreateNsec3NameError("example", nextCloser: "www.example", iterations: 0, salt: [])[1];
        nextCloser.Flags = flags;

        var result = await zones.CreateValidator().ValidateAsync(CreateMessage("www.example", DnsQueryType.A, [answer, signature], zones.SignEach("example", nextCloser)), XunitCancellationToken);

        Assert.Equal(expectedStatus, result.Status);
    }

    [Theory]
    [InlineData(0x00, DnssecValidationStatus.Secure)]
    [InlineData(0x02, DnssecValidationStatus.Bogus)]
    [InlineData(0x80, DnssecValidationStatus.Bogus)]
    public async Task ValidateAsync_IgnoresTheNsec3RecordsWithUnknownFlags(byte flags, DnssecValidationStatus expectedStatus)
    {
        using var zones = new SignedZones(".", "example");
        var records = CreateNsec3NameError("example", nextCloser: "www.example", iterations: 0, salt: []);
        foreach (var record in records)
        {
            record.Flags = flags;
        }

        var result = await zones.CreateValidator().ValidateAsync(CreateMessage("www.example", DnsQueryType.A, [], zones.SignEach("example", records), DnsResponseCode.NameError), XunitCancellationToken);

        Assert.Equal(expectedStatus, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_BogusWhenTheNsec3RecordsOfAZoneHaveDifferentParameters()
    {
        using var zones = new SignedZones(".", "example");
        DnsNsec3Record[] records =
        [
            CreateNsec3NameError("example", nextCloser: "www.example", iterations: 0, salt: [])[0],
            .. CreateNsec3NameError("example", nextCloser: "www.example", iterations: 0, salt: [1])[1..],
        ];

        var result = await zones.CreateValidator().ValidateAsync(CreateMessage("www.example", DnsQueryType.A, [], zones.SignEach("example", records), DnsResponseCode.NameError), XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.InvalidDenialProof);
    }

    // ent.example has no record, but a.ent.example exists: the name exists, and the NSEC record that covers it proves it
    [Theory]
    [InlineData("example", "a.ent.example", DnsQueryType.A, DnsResponseCode.NoError, DnssecValidationStatus.Secure)]
    [InlineData("example", "a.ent.example", DnsQueryType.TXT, DnsResponseCode.NoError, DnssecValidationStatus.Secure)]
    [InlineData("example", "a.ent.example", DnsQueryType.DS, DnsResponseCode.NoError, DnssecValidationStatus.Secure)]
    [InlineData("example", "b.a.ent.example", DnsQueryType.A, DnsResponseCode.NoError, DnssecValidationStatus.Secure)]
    [InlineData("b.example", "a.ent.example", DnsQueryType.A, DnsResponseCode.NoError, DnssecValidationStatus.Secure)]
    [InlineData("example", "a.ent.example", DnsQueryType.A, DnsResponseCode.NameError, DnssecValidationStatus.Bogus)]
    [InlineData("example", "z.example", DnsQueryType.A, DnsResponseCode.NoError, DnssecValidationStatus.Bogus)]
    [InlineData("a.ent.example", "example", DnsQueryType.A, DnsResponseCode.NoError, DnssecValidationStatus.Bogus)]
    public async Task ValidateAsync_NoDataForAnEmptyNonTerminalWithNsec(string owner, string next, DnsQueryType type, DnsResponseCode responseCode, DnssecValidationStatus expectedStatus)
    {
        using var zones = new SignedZones(".", "example");
        DnsQueryType[] types = owner is "example" ? [DnsQueryType.SOA, DnsQueryType.NS, DnsQueryType.NSEC, DnsQueryType.RRSIG] : [DnsQueryType.A, DnsQueryType.NSEC, DnsQueryType.RRSIG];

        var result = await zones.CreateValidator().ValidateAsync(CreateMessage("ent.example", type, [], zones.SignEach("example", CreateNsec(owner, next, types)), responseCode), XunitCancellationToken);

        Assert.Equal(expectedStatus, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_SecureWhenTheQuestionIsTheNameOfAWildcard()
    {
        using var zones = new SignedZones(".", "example");

        // The Labels field of the signature does not count the * label (RFC 4034 section 3.1.3), but the record is not expanded
        var result = await zones.CreateValidator().ValidateAsync(zones.CreateSignedAddressResponse("*.w.example", "example"), XunitCancellationToken);
        Assert.Empty(result.Issues);
        Assert.Equal(DnssecValidationStatus.Secure, result.Status);

        // The expansion of the wildcard, even to a name that starts with *, needs the proof that the name does not exist
        foreach (var name in new[] { "a.w.example", "*.a.w.example" })
        {
            var wildcard = zones.CreateSignedAddressResponse("*.w.example", "example");
            var response = CreateMessage(name, DnsQueryType.A, [.. wildcard.Answers]);
            foreach (var record in response.Answers)
            {
                record.Name = name;
            }

            result = await zones.CreateValidator().ValidateAsync(response, XunitCancellationToken);
            Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
            Assert.Equal(DnssecValidationIssueCode.InvalidDenialProof, Assert.Single(result.Issues).Code);
        }
    }

    [Fact]
    public async Task ValidateAsync_AnyQuestion_ValidatesEveryRrsetOfTheName()
    {
        using var zones = new SignedZones(".", "example");
        DnsRecord[] records =
        [
            .. zones.SignEach("example", CreateAddress("www.example")),
            .. zones.SignEach("example", CreateNsec("www.example", "z.example", [DnsQueryType.A, DnsQueryType.NSEC, DnsQueryType.RRSIG])),
        ];

        var result = await ValidateAnyAsync("www.example", records);
        Assert.Empty(result.Issues);
        Assert.Equal(DnssecValidationStatus.Secure, result.Status);

        // One RRset without its signature
        result = await ValidateAnyAsync("www.example", records[..3]);
        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Equal(DnssecValidationIssueCode.MissingRrsig, Assert.Single(result.Issues).Code);

        // An RRset of another name does not answer the question
        result = await ValidateAnyAsync("www.example", [.. records, .. zones.SignEach("example", CreateAddress("other.example"))]);
        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Equal(DnssecValidationIssueCode.InvalidData, Assert.Single(result.Issues).Code);

        // A CNAME answers the question by itself
        var cname = CreateRecord(new DnsCnameRecord { CanonicalName = "www.example" }, "alias.example", DnsQueryType.CNAME);
        result = await ValidateAnyAsync("alias.example", zones.SignEach("example", cname));
        Assert.Equal(DnssecValidationStatus.Secure, result.Status);

        // The CNAME that a server synthesizes from a DNAME is not signed
        var dname = CreateRecord(new DnsDnameRecord { Target = "example" }, "d.example", DnsQueryType.DNAME);
        cname = CreateRecord(new DnsCnameRecord { CanonicalName = "www.example" }, "www.d.example", DnsQueryType.CNAME);
        result = await ValidateAnyAsync("www.d.example", [.. zones.SignEach("example", dname), cname, .. records]);
        Assert.Equal(DnssecValidationStatus.Secure, result.Status);

        Task<DnssecValidationResult> ValidateAnyAsync(string name, DnsRecord[] answers) => zones.CreateValidator().ValidateAsync(CreateMessage(name, DnsQueryType.ANY, answers), XunitCancellationToken);
    }

    [Fact]
    public async Task ValidateAsync_AnyQuestion_UnsignedZoneIsInsecure()
    {
        using var zones = new SignedZones(".");
        zones.SetResponse(CreateMessage("unsigned", DnsQueryType.DS, [], zones.SignEach(".", CreateNsec("unsigned", "z", [DnsQueryType.NS, DnsQueryType.NSEC, DnsQueryType.RRSIG]))));

        var result = await zones.CreateValidator().ValidateAsync(CreateMessage("www.unsigned", DnsQueryType.ANY, [CreateAddress("www.unsigned")]), XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Insecure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_AnyQuestion_ANameWithRecordsDoesNotProveTheirAbsence()
    {
        using var zones = new SignedZones(".", "example");
        var nsec = zones.SignEach("example", CreateNsec("www.example", "z.example", [DnsQueryType.A, DnsQueryType.NSEC, DnsQueryType.RRSIG]));

        var result = await zones.CreateValidator().ValidateAsync(CreateMessage("www.example", DnsQueryType.ANY, [], nsec), XunitCancellationToken);
        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Equal(DnssecValidationIssueCode.InvalidDenialProof, Assert.Single(result.Issues).Code);

        // An empty non-terminal has no record
        var emptyNonTerminal = zones.SignEach("example", CreateNsec("example", "a.ent.example", [DnsQueryType.SOA, DnsQueryType.NS, DnsQueryType.NSEC, DnsQueryType.RRSIG]));
        result = await zones.CreateValidator().ValidateAsync(CreateMessage("ent.example", DnsQueryType.ANY, [], emptyNonTerminal), XunitCancellationToken);
        Assert.Equal(DnssecValidationStatus.Secure, result.Status);

        var nsec3 = zones.SignEach("example", CreateNsec3("example", HashNsec3("ent.example"), Increment(HashNsec3("ent.example")), flags: 0, []));
        result = await zones.CreateValidator().ValidateAsync(CreateMessage("ent.example", DnsQueryType.ANY, [], nsec3), XunitCancellationToken);
        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_EmptyNonTerminalIsNotAZoneCut()
    {
        using var zones = new SignedZones(".", "example");
        zones.SetResponse(CreateMessage("ent.example", DnsQueryType.DS, [], zones.SignEach("example", CreateNsec("example", "a.ent.example", [DnsQueryType.SOA, DnsQueryType.NS]))));
        zones.SetResponse(CreateMessage("a.ent.example", DnsQueryType.DS, [], zones.SignEach("example", CreateNsec("a.ent.example", "example", [DnsQueryType.A]))));

        var result = await zones.CreateValidator().ValidateAsync(CreateMessage("a.ent.example", DnsQueryType.A, [CreateAddress("a.ent.example")]), XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Equal(DnssecValidationIssueCode.MissingRrsig, Assert.Single(result.Issues).Code);
    }

    [Theory]
    [InlineData(100u, 200u, 300u, 400, 100u)]
    [InlineData(200u, 100u, 300u, 400, 100u)]
    [InlineData(604_800u, 604_800u, 3600u, 7200, 3600u)]
    [InlineData(604_800u, 604_800u, 3600u, 10, 10u)]
    public async Task ValidateAsync_LowersTheTimeToLiveToWhatTheSignatureAllows(uint timeToLive, uint signatureTimeToLive, uint originalTimeToLive, int secondsBeforeExpiration, uint expected)
    {
        using var zones = new SignedZones(".", "example");
        DnsRecord[] records = [CreateAddress("www.example"), CreateAddress("www.example")];
        ((DnsARecord)records[1]).Address = IPAddress.Parse("192.0.2.2");
        var signature = zones.Sign("example", records, originalTimeToLive, TimeSpan.FromSeconds(secondsBeforeExpiration));
        var otherSignature = CloneSignature(signature);
        otherSignature.Signature[0] ^= 1;
        otherSignature.TimeToLive = 604_800;
        signature.TimeToLive = signatureTimeToLive;
        records[0].TimeToLive = 604_800;
        records[1].TimeToLive = timeToLive;

        var response = CreateMessage("www.example", DnsQueryType.A, [.. records, otherSignature, signature]);
        var result = await zones.CreateValidator().ValidateAsync(response, XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
        Assert.All(response.Answers, record => Assert.Equal(expected, record.TimeToLive));
    }

    [Fact]
    public async Task ValidateAsync_LowersTheTimeToLiveOfTheDenialRecordsAndOfTheSynthesizedCname()
    {
        using var zones = new SignedZones(".", "example");
        var dname = CreateRecord(new DnsDnameRecord { Target = "new.example" }, "old.example", DnsQueryType.DNAME);
        var dnameSignature = zones.Sign("example", [dname], originalTtl: 60);
        var cname = CreateRecord(new DnsCnameRecord { CanonicalName = "www.new.example" }, "www.old.example", DnsQueryType.CNAME);
        var nsec = CreateNsec("www.new.example", "example", [DnsQueryType.TXT]);
        var nsecSignature = zones.Sign("example", [nsec], originalTtl: 30);

        var response = CreateMessage("www.old.example", DnsQueryType.A, [dname, dnameSignature, cname], [nsec, nsecSignature]);
        var result = await zones.CreateValidator().ValidateAsync(response, XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
        Assert.All(response.Answers, record => Assert.Equal(60u, record.TimeToLive));
        Assert.All(response.Authorities, record => Assert.Equal(30u, record.TimeToLive));
    }

    [Theory]
    [InlineData("example", "www.example")]
    [InlineData("EXAMPLE.", "www.example")]
    [InlineData("sub.example", "www.sub.example")]
    public async Task ValidateAsync_SecureWithATrustAnchorBelowTheRoot(string anchorName, string name)
    {
        using var zones = new SignedZones(".", "example", "sub.example");
        zones.TrustAnchors = [zones.CreateTrustAnchor(anchorName)];

        var result = await zones.CreateValidator().ValidateAsync(zones.CreateSignedAddressResponse(name, anchorName), XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Secure, result.Status);
        Assert.Equal(new QueryKey(DnssecCanonicalizer.ToDisplayName(anchorName), DnsQueryType.DNSKEY), Assert.Single(zones.Queries));
    }

    [Fact]
    public async Task ValidateAsync_WithATrustAnchorForTheRootAndOneForAZone()
    {
        // "internal" is signed, but the root has no DS record for it
        using var zones = new SignedZones(".", "example", "internal");
        zones.SetResponse(CreateMessage("internal", DnsQueryType.DS, [], zones.SignEach(".", CreateNsec(".", "z", [DnsQueryType.SOA, DnsQueryType.NS])), DnsResponseCode.NameError));
        zones.TrustAnchors = [zones.CreateTrustAnchor("."), zones.CreateTrustAnchor("internal")];

        Assert.Equal(DnssecValidationStatus.Secure, (await zones.CreateValidator().ValidateAsync(zones.CreateSignedAddressResponse("www.example", "example"), XunitCancellationToken)).Status);
        Assert.Equal(DnssecValidationStatus.Secure, (await zones.CreateValidator().ValidateAsync(zones.CreateSignedAddressResponse("www.internal", "internal"), XunitCancellationToken)).Status);

        zones.TrustAnchors = [zones.CreateTrustAnchor(".")];
        Assert.Equal(DnssecValidationStatus.Bogus, (await zones.CreateValidator().ValidateAsync(zones.CreateSignedAddressResponse("www.internal", "internal"), XunitCancellationToken)).Status);
    }

    [Theory]
    [InlineData(null, false, DnssecValidationStatus.Bogus)]
    [InlineData("signed.example", false, DnssecValidationStatus.Bogus)]
    [InlineData("example", false, DnssecValidationStatus.Bogus)]
    [InlineData(".", false, DnssecValidationStatus.Bogus)]
    [InlineData("signed.example", true, DnssecValidationStatus.Bogus)]
    [InlineData("example", true, DnssecValidationStatus.Bogus)]
    public async Task ValidateAsync_SignedZoneBelowAnUnsignedOne_AnInvalidSignatureIsBogusWhateverItsSignerIs(string? signerName, bool onlyZoneAnchor, DnssecValidationStatus expectedStatus)
    {
        using var zones = CreateSignedZoneBelowAnUnsignedOne();
        if (onlyZoneAnchor)
        {
            zones.TrustAnchors = [zones.CreateTrustAnchor("signed.example")];
        }

        var address = CreateAddress("www.signed.example");
        DnsRecord[] answers = signerName is null ? [address] : [address, CreateInvalidSignature(zones, address, signerName)];

        var result = await zones.CreateValidator().ValidateAsync(CreateMessage("www.signed.example", DnsQueryType.A, answers), XunitCancellationToken);

        Assert.Equal(expectedStatus, result.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidateAsync_SignedZoneBelowAnUnsignedOne_IsSecure(bool onlyZoneAnchor)
    {
        using var zones = CreateSignedZoneBelowAnUnsignedOne();
        if (onlyZoneAnchor)
        {
            zones.TrustAnchors = [zones.CreateTrustAnchor("signed.example")];
        }

        var address = CreateAddress("www.signed.example");
        var validAnswer = zones.SignEach("signed.example", address);
        Assert.Equal(DnssecValidationStatus.Secure, (await zones.CreateValidator().ValidateAsync(CreateMessage("www.signed.example", DnsQueryType.A, validAnswer), XunitCancellationToken)).Status);

        // Another signature that cannot be checked does not matter
        var answerWithExtraSignature = CreateMessage("www.signed.example", DnsQueryType.A, [.. validAnswer, CreateInvalidSignature(zones, address, "example")]);
        Assert.Equal(DnssecValidationStatus.Secure, (await zones.CreateValidator().ValidateAsync(answerWithExtraSignature, XunitCancellationToken)).Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("example")]
    [InlineData("signed.example")]
    public async Task ValidateAsync_SignedZoneBelowAnUnsignedOne_ADenialItDidNotSignIsBogus(string? signerName)
    {
        using var zones = CreateSignedZoneBelowAnUnsignedOne();
        var nsec = CreateNsec("vvv.signed.example", "zzz.signed.example", [DnsQueryType.A]);
        DnsRecord[] authorities = signerName is null ? [] : [nsec, CreateInvalidSignature(zones, nsec, signerName)];

        foreach (var responseCode in new[] { DnsResponseCode.NameError, DnsResponseCode.NoError })
        {
            var result = await zones.CreateValidator().ValidateAsync(CreateMessage("www.signed.example", DnsQueryType.A, [], authorities, responseCode), XunitCancellationToken);
            Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("example")]
    [InlineData("sub.example")]
    public async Task ValidateAsync_UnsignedZoneAboveASignedOne_IsInsecure(string? signerName)
    {
        // The DS record of the signed zone is in the unsigned one
        using var zones = CreateSignedZoneBelowAnUnsignedOne();
        var address = CreateAddress("www.sub.example");
        DnsRecord[] answers = signerName is null ? [address] : [address, CreateInvalidSignature(zones, address, signerName)];

        Assert.Equal(DnssecValidationStatus.Insecure, (await zones.CreateValidator().ValidateAsync(CreateMessage("www.sub.example", DnsQueryType.A, answers), XunitCancellationToken)).Status);
        Assert.Equal(DnssecValidationStatus.Insecure, (await zones.CreateValidator().ValidateAsync(CreateMessage("signed.example", DnsQueryType.DS, []), XunitCancellationToken)).Status);
    }

    [Theory]
    [InlineData(true, DnssecValidationStatus.Insecure)]
    [InlineData(false, DnssecValidationStatus.Bogus)]
    public async Task ValidateAsync_CnameFromAnUnsignedZoneToASignedOne(bool isTargetValid, DnssecValidationStatus expectedStatus)
    {
        using var zones = CreateSignedZoneBelowAnUnsignedOne();
        var cname = CreateRecord(new DnsCnameRecord { CanonicalName = "www.signed.example" }, "www.example", DnsQueryType.CNAME);
        var address = CreateAddress("www.signed.example");
        var signature = isTargetValid ? zones.Sign("signed.example", [address]) : CreateInvalidSignature(zones, address, "example");

        var result = await zones.CreateValidator().ValidateAsync(CreateMessage("www.example", DnsQueryType.A, [cname, address, signature]), XunitCancellationToken);

        Assert.Equal(expectedStatus, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_CnameFromASignedZoneToANameThatDoesNotExistInAnUnsignedOne_IsInsecure()
    {
        using var zones = CreateSignedZoneBelowAnUnsignedOne();
        var cname = CreateRecord(new DnsCnameRecord { CanonicalName = "none.example" }, "www.signed.example", DnsQueryType.CNAME);
        var nsec = CreateNsec("a.example", "z.example", [DnsQueryType.A]);

        var result = await zones.CreateValidator().ValidateAsync(CreateMessage("www.signed.example", DnsQueryType.A, zones.SignEach("signed.example", cname), [nsec, CreateInvalidSignature(zones, nsec, "example")], DnsResponseCode.NameError), XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Insecure, result.Status);
    }

    [Fact]
    public async Task ValidateAsync_WildcardAnswerOfASignedZoneBelowAnUnsignedOne_IsSecure()
    {
        using var zones = CreateSignedZoneBelowAnUnsignedOne();
        var wildcard = CreateAddress("*.signed.example");
        var signature = zones.Sign("signed.example", [wildcard]);
        var address = CreateAddress("www.signed.example");
        signature = CopySignature(signature, address.Name);
        var nsec = zones.SignEach("signed.example", CreateNsec("*.signed.example", "zzz.signed.example", [DnsQueryType.A]));

        Assert.Equal(DnssecValidationStatus.Secure, (await zones.CreateValidator().ValidateAsync(CreateMessage("www.signed.example", DnsQueryType.A, [address, signature], nsec), XunitCancellationToken)).Status);
        Assert.Equal(DnssecValidationStatus.Bogus, (await zones.CreateValidator().ValidateAsync(CreateMessage("www.signed.example", DnsQueryType.A, [address, signature]), XunitCancellationToken)).Status);
    }

    /// <summary>The root zone proves that "example" is not signed, and "signed.example" has a trust anchor.</summary>
    private static SignedZones CreateSignedZoneBelowAnUnsignedOne()
    {
        var zones = new SignedZones(".", "signed.example");
        zones.SetResponse(CreateMessage("example", DnsQueryType.DS, [], zones.SignEach(".", CreateNsec("example", "f", [DnsQueryType.NS, DnsQueryType.NSEC, DnsQueryType.RRSIG]))));

        // Names without a zone cut
        zones.SetResponse(CreateMessage("www.signed.example", DnsQueryType.DS, [], zones.SignEach("signed.example", CreateNsec("www.signed.example", "x.signed.example", [DnsQueryType.A]))));
        foreach (var name in new[] { "www.example", "sub.example", "www.sub.example", "none.example" })
        {
            zones.SetResponse(CreateMessage(name, DnsQueryType.DS, []));
        }

        zones.TrustAnchors = [zones.CreateTrustAnchor("."), zones.CreateTrustAnchor("signed.example")];
        return zones;
    }

    private static DnsRrsigRecord CreateInvalidSignature(SignedZones zones, DnsRecord record, string signerName)
    {
        var signature = zones.Sign(".", [record]);
        signature.SignerName = signerName;
        signature.Signature = new byte[64];
        return signature;
    }

    private static DnsRrsigRecord CopySignature(DnsRrsigRecord signature, string name)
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
                Signature = signature.Signature,
            },
            name,
            DnsQueryType.RRSIG);
    }

    [Fact]
    public async Task ValidateAsync_ManyLongNames_AllocatesLittleForEachRrset()
    {
        // Each link of the chain is compared with each RRset: the names must not be split into their labels each time
        const int RrsetCount = 1600;
        using var zones = new SignedZones(".", "example");
        var parent = string.Join('.', Enumerable.Repeat("a", 118)) + ".example";
        var answers = new List<DnsRecord>();
        for (var i = 0; i < 16; i++)
        {
            answers.Add(CreateRecord(new DnsCnameRecord { CanonicalName = $"q{i + 1}.{parent}" }, $"q{i}.{parent}", DnsQueryType.CNAME));
        }

        for (var i = 0; i < RrsetCount; i++)
        {
            answers.Add(CreateRecord(new DnsDnameRecord { Target = "x" }, $"d{i}.{parent}", DnsQueryType.DNAME));
        }

        var message = CreateMessage("q0." + parent, DnsQueryType.A, [.. answers]);
        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread();
        var task = zones.CreateValidator().ValidateAsync(message, XunitCancellationToken);
        allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBytes;

        // The validation does not query any zone, so it completes on this thread
        Assert.True(task.IsCompleted);
        Assert.Equal(DnssecValidationStatus.Bogus, (await task).Status);
        Assert.InRange(allocatedBytes, 0, RrsetCount * 10_000L);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData(".", "")]
    [InlineData("example", "")]
    [InlineData("example", ".")]
    [InlineData("example.", "example")]
    [InlineData("WWW.example", "www.EXAMPLE.")]
    [InlineData("a.example", "z.example")]
    [InlineData("z.a.example", "z.example")]
    [InlineData("yljkjljk.a.example", "Z.a.example")]
    [InlineData("notexample", "example")]
    [InlineData("a.b.c", "b.c")]
    [InlineData("a..b", "a.b")]
    [InlineData("com.example", "example.com")]
    public void CanonicalNames_CompareLikeTheirLabels(string left, string right)
    {
        var leftLabels = GetLabels(left);
        var rightLabels = GetLabels(right);
        Assert.Equal(Math.Sign(CompareLabels(leftLabels, rightLabels)), Math.Sign(DnssecCanonicalizer.CompareCanonicalNames(left, right)));
        Assert.Equal(Math.Sign(CompareLabels(rightLabels, leftLabels)), Math.Sign(DnssecCanonicalizer.CompareCanonicalNames(right, left)));
        Assert.Equal(rightLabels.Length <= leftLabels.Length && CompareLabels(leftLabels[^rightLabels.Length..], rightLabels) is 0, DnssecCanonicalizer.IsAncestorOrEqual(right, left));
        Assert.Equal(leftLabels.Length <= rightLabels.Length && CompareLabels(rightLabels[^leftLabels.Length..], leftLabels) is 0, DnssecCanonicalizer.IsAncestorOrEqual(left, right));

        static string[] GetLabels(string name)
        {
            name = name is [.., '.'] ? name[..^1] : name;
            return name.Length is 0 ? [] : name.ToLowerInvariant().Split('.');
        }

        static int CompareLabels(string[] left, string[] right)
        {
            for (var i = 1; i <= Math.Min(left.Length, right.Length); i++)
            {
                var comparison = string.CompareOrdinal(left[^i], right[^i]);
                if (comparison is not 0)
                    return comparison;
            }

            return left.Length.CompareTo(right.Length);
        }
    }

    [Fact]
    public async Task ValidateAsync_TheClosestTrustAnchorApplies()
    {
        using var zones = new SignedZones(".", "example");
        var rootAnchor = zones.CreateTrustAnchor(".");
        zones.TrustAnchors = [rootAnchor, new DnssecTrustAnchor("example", rootAnchor.KeyTag, rootAnchor.Algorithm, rootAnchor.DigestType, rootAnchor.Digest.ToArray())];

        var result = await zones.CreateValidator().ValidateAsync(zones.CreateSignedAddressResponse("www.example", "example"), XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue is { Code: DnssecValidationIssueCode.MissingDs, Name: "example" });
    }

    [Fact]
    public async Task ValidateAsync_IndeterminateWithoutATrustAnchorForTheName()
    {
        using var zones = new SignedZones(".", "example", "internal");
        zones.TrustAnchors = [zones.CreateTrustAnchor("internal")];

        var result = await zones.CreateValidator().ValidateAsync(zones.CreateSignedAddressResponse("www.example", "example"), XunitCancellationToken);

        Assert.Equal(DnssecValidationStatus.Indeterminate, result.Status);
        Assert.Equal(DnssecValidationIssueCode.MissingDs, Assert.Single(result.Issues).Code);
        Assert.Empty(zones.Queries);
    }

    [Theory]
    [InlineData(new byte[] { 1 }, new byte[0], DnssecValidationStatus.Secure)]
    [InlineData(new byte[] { 1, 2 }, new byte[0], DnssecValidationStatus.Secure)]
    [InlineData(new byte[] { 1 }, new byte[] { 2 }, DnssecValidationStatus.Bogus)]
    [InlineData(new byte[] { 1 }, new byte[] { 4 }, DnssecValidationStatus.Bogus)]
    [InlineData(new byte[] { 1 }, new byte[] { 3 }, DnssecValidationStatus.Secure)]
    [InlineData(new byte[] { 4 }, new byte[] { 2 }, DnssecValidationStatus.Secure)]
    [InlineData(new byte[0], new byte[] { 3 }, DnssecValidationStatus.Insecure)]
    public async Task ValidateAsync_SelectsTheDsRecordsByDigestType(byte[] validDigestTypes, byte[] invalidDigestTypes, DnssecValidationStatus expectedStatus)
    {
        using var zones = new SignedZones(".", "example");
        var records = new List<DnsRecord>();
        foreach (var digestType in validDigestTypes.Concat(invalidDigestTypes))
        {
            var ds = CreateDs("example", zones.GetKey("example"));
            ds.DigestType = digestType;
            ds.Digest = validDigestTypes.Contains(digestType) ? DnssecCanonicalizer.ComputeDigest("example", zones.GetKey("example"), digestType) : [1, 2, 3];
            records.Add(ds);
        }

        zones.SetResponse(CreateMessage("example", DnsQueryType.DS, [.. records, zones.Sign(".", records)]));

        var result = await zones.CreateValidator().ValidateAsync(zones.CreateSignedAddressResponse("www.example", "example"), XunitCancellationToken);

        Assert.Equal(expectedStatus, result.Status);
        Assert.Equal(expectedStatus is DnssecValidationStatus.Insecure, result.Issues.Any(issue => issue.Code is DnssecValidationIssueCode.UnsupportedDigest));
    }

    [Theory]
    [InlineData(false, DnssecValidationStatus.Insecure)]
    [InlineData(true, DnssecValidationStatus.Secure)]
    public async Task ValidateAsync_DisregardsTheDsRecordsWithAnUnsupportedAlgorithm(bool hasSupportedDs, DnssecValidationStatus expectedStatus)
    {
        using var zones = new SignedZones(".", "example");
        var unsupportedDs = CreateDs("example", zones.GetKey("example"));
        unsupportedDs.Algorithm = 12;
        var supportedDs = CreateDs("example", zones.GetKey("example"));
        // The stronger digest has an unsupported algorithm, so it does not replace the SHA-1 one
        supportedDs.DigestType = 1;
        supportedDs.Digest = DnssecCanonicalizer.ComputeDigest("example", zones.GetKey("example"), digestType: 1);
        DnsRecord[] records = hasSupportedDs ? [unsupportedDs, supportedDs] : [unsupportedDs];
        zones.SetResponse(CreateMessage("example", DnsQueryType.DS, [.. records, zones.Sign(".", records)]));

        var result = await zones.CreateValidator().ValidateAsync(zones.CreateSignedAddressResponse("www.example", "example"), XunitCancellationToken);

        Assert.Equal(expectedStatus, result.Status);
        Assert.Equal(!hasSupportedDs, result.Issues.Any(issue => issue.Code is DnssecValidationIssueCode.UnsupportedAlgorithm));
    }

    [Fact]
    public async Task QueryAsync_LocalValidation_KeepsTheChainOfTrustUntilItExpires()
    {
        using var zones = new SignedZones(".", "example");
        zones.SetKeys("example", [zones.GetKey("example")], originalTtl: 600);
        zones.SetResponse(zones.CreateSignedAddressResponse("www.example", "example"));
        zones.SetResponse(zones.CreateSignedAddressResponse("mail.example", "example"));
        using var client = zones.CreateClient();

        Assert.Equal(DnssecValidationStatus.Secure, (await client.QueryAsync("www.example", DnsQueryType.A, XunitCancellationToken)).DnssecValidationResult.Status);
        Assert.Equal([new("www.example", DnsQueryType.A), new(".", DnsQueryType.DNSKEY), new("example", DnsQueryType.DS), new("example", DnsQueryType.DNSKEY)], zones.TakeQueries());

        zones.TimeProvider.UtcNow += TimeSpan.FromSeconds(599);
        Assert.Equal(DnssecValidationStatus.Secure, (await client.QueryAsync("mail.example", DnsQueryType.A, XunitCancellationToken)).DnssecValidationResult.Status);
        Assert.Equal([new("mail.example", DnsQueryType.A)], zones.TakeQueries());

        // The records of the root zone and the DS record have a TTL of one hour, but the entry of a zone expires with the first of its records
        zones.TimeProvider.UtcNow += TimeSpan.FromSeconds(1);
        Assert.Equal(DnssecValidationStatus.Secure, (await client.QueryAsync("www.example", DnsQueryType.A, XunitCancellationToken)).DnssecValidationResult.Status);
        Assert.Equal([new("www.example", DnsQueryType.A), new("example", DnsQueryType.DS), new("example", DnsQueryType.DNSKEY)], zones.TakeQueries());
    }

    [Fact]
    public async Task QueryAsync_LocalValidation_DoesNotKeepTheChainOfTrustAfterItsSignaturesExpire()
    {
        using var zones = new SignedZones(".", "example");
        zones.SetKeys("example", [zones.GetKey("example")], expiration: TimeSpan.FromSeconds(10));
        zones.SetResponse(zones.CreateSignedAddressResponse("www.example", "example"));
        using var client = zones.CreateClient();

        Assert.Equal(DnssecValidationStatus.Secure, (await client.QueryAsync("www.example", DnsQueryType.A, XunitCancellationToken)).DnssecValidationResult.Status);

        zones.TimeProvider.UtcNow += TimeSpan.FromSeconds(11);
        var result = (await client.QueryAsync("www.example", DnsQueryType.A, XunitCancellationToken)).DnssecValidationResult;
        Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.SignatureExpired);
    }

    [Fact]
    public async Task QueryAsync_LocalValidation_KeepsTheProofOfAnUnsignedDelegation()
    {
        using var zones = new SignedZones(".");
        zones.SetResponse(CreateMessage("unsigned", DnsQueryType.DS, [], zones.SignEach(".", CreateNsec("unsigned", "z", [DnsQueryType.NS]))));
        zones.SetResponse(CreateMessage("unsigned", DnsQueryType.A, [CreateAddress("unsigned")]));
        using var client = zones.CreateClient();

        Assert.Equal(DnssecValidationStatus.Insecure, (await client.QueryAsync("unsigned", DnsQueryType.A, XunitCancellationToken)).DnssecValidationResult.Status);
        Assert.HasCount(3, zones.TakeQueries());
        Assert.Equal(DnssecValidationStatus.Insecure, (await client.QueryAsync("unsigned", DnsQueryType.A, XunitCancellationToken)).DnssecValidationResult.Status);
        Assert.Single(zones.TakeQueries());
    }

    [Fact]
    public async Task QueryAsync_LocalValidation_DoesNotKeepTheFailures()
    {
        using var zones = new SignedZones(".", "example");
        zones.SetResponse(zones.CreateSignedAddressResponse("www.example", "example"));
        var isFailing = true;
        zones.BeforeResponse = (query, _) => isFailing && query is { Name: "example", Type: DnsQueryType.DNSKEY } ? throw new IOException("The server is not available") : Task.CompletedTask;
        using var client = zones.CreateClient();

        var result = (await client.QueryAsync("www.example", DnsQueryType.A, XunitCancellationToken)).DnssecValidationResult;
        Assert.Equal(DnssecValidationStatus.Indeterminate, result.Status);
        Assert.Equal(DnssecValidationIssueCode.ChainQueryFailed, Assert.Single(result.Issues).Code);

        isFailing = false;
        zones.TakeQueries();
        Assert.Equal(DnssecValidationStatus.Secure, (await client.QueryAsync("www.example", DnsQueryType.A, XunitCancellationToken)).DnssecValidationResult.Status);
        Assert.Equal([new("www.example", DnsQueryType.A), new("example", DnsQueryType.DS), new("example", DnsQueryType.DNSKEY)], zones.TakeQueries());
    }

    [Fact]
    public async Task QueryAsync_LocalValidation_TheCachedChainOfTrustDoesNotValidateAForgedAnswer()
    {
        using var zones = new SignedZones(".", "example");
        var response = zones.CreateSignedAddressResponse("www.example", "example");
        zones.SetResponse(response);
        zones.SetResponse(CreateMessage("www.example", DnsQueryType.DS, [], zones.SignEach("example", CreateNsec("www.example", "example", [DnsQueryType.A]))));
        using var client = zones.CreateClient();
        Assert.Equal(DnssecValidationStatus.Secure, (await client.QueryAsync("www.example", DnsQueryType.A, XunitCancellationToken)).DnssecValidationResult.Status);

        ((DnsARecord)response.Answers[0]).Address = IPAddress.Parse("203.0.113.1");
        Assert.Equal(DnssecValidationStatus.Bogus, (await client.QueryAsync("www.example", DnsQueryType.A, XunitCancellationToken)).DnssecValidationResult.Status);

        zones.SetResponse(CreateMessage("www.example", DnsQueryType.A, [response.Answers[0]]));
        for (var i = 0; i < 2; i++)
        {
            var result = (await client.QueryAsync("www.example", DnsQueryType.A, XunitCancellationToken)).DnssecValidationResult;
            Assert.Equal(DnssecValidationStatus.Bogus, result.Status);
            Assert.Contains(result.Issues, issue => issue.Code is DnssecValidationIssueCode.MissingRrsig);
        }

        // The name is not a zone cut, which is kept too, so it cannot sign its own records
        zones.SetResponse(CreateMessage("www.example", DnsQueryType.A, [response.Answers[0], CreateSelfSignature(response.Answers[0], zones)]));
        Assert.Equal(DnssecValidationStatus.Bogus, (await client.QueryAsync("www.example", DnsQueryType.A, XunitCancellationToken)).DnssecValidationResult.Status);

        static DnsRrsigRecord CreateSelfSignature(DnsRecord record, SignedZones zones)
        {
            var signature = zones.Sign("example", [record]);
            signature.SignerName = "www.example";
            return signature;
        }
    }

    [Fact]
    public async Task QueryAsync_LocalValidation_ReplacedTrustAnchorsDoNotUseTheKeptChainOfTrust()
    {
        using var zones = new SignedZones(".", "example");
        zones.SetResponse(zones.CreateSignedAddressResponse("www.example", "example"));
        var options = zones.CreateClientOptions();
        using var client = zones.CreateClient(options);
        Assert.Equal(DnssecValidationStatus.Secure, (await client.QueryAsync("www.example", DnsQueryType.A, XunitCancellationToken)).DnssecValidationResult.Status);

        var trustAnchors = zones.TrustAnchors.ToList();
        options.DnssecTrustAnchors = trustAnchors;
        zones.TakeQueries();
        Assert.Equal(DnssecValidationStatus.Secure, (await client.QueryAsync("www.example", DnsQueryType.A, XunitCancellationToken)).DnssecValidationResult.Status);
        Assert.Single(zones.TakeQueries()); // The same anchors in another list

        trustAnchors[0] = DnssecTrustAnchors.Root[0];
        Assert.Equal(DnssecValidationStatus.Bogus, (await client.QueryAsync("www.example", DnsQueryType.A, XunitCancellationToken)).DnssecValidationResult.Status);
    }

    [Fact]
    public async Task QueryAsync_LocalValidation_ConcurrentQueriesShareTheChainQueries()
    {
        using var zones = new SignedZones(".", "example");
        zones.SetResponse(zones.CreateSignedAddressResponse("www.example", "example"));
        var addressQueries = 0;
        var allStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        zones.BeforeResponse = (query, cancellationToken) =>
        {
            if (query.Type is DnsQueryType.A && Interlocked.Increment(ref addressQueries) is 20)
            {
                allStarted.SetResult();
            }

            return query.Type is DnsQueryType.A ? Task.CompletedTask : allStarted.Task.WaitAsync(cancellationToken);
        };
        using var client = zones.CreateClient();

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => client.QueryAsync("www.example", DnsQueryType.A, XunitCancellationToken))));

        Assert.All(responses, response => Assert.Equal(DnssecValidationStatus.Secure, response.DnssecValidationResult.Status));
        Assert.Equal([new(".", DnsQueryType.DNSKEY), new("example", DnsQueryType.DS), new("example", DnsQueryType.DNSKEY)], zones.TakeQueries().Where(query => query.Type is not DnsQueryType.A));
    }

    [Fact]
    public async Task QueryAsync_LocalValidation_CancelingAQueryDoesNotFailTheOnesThatShareItsChainQueries()
    {
        using var zones = new SignedZones(".", "example");
        zones.SetResponse(zones.CreateSignedAddressResponse("www.example", "example"));
        var chainStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        zones.BeforeResponse = (query, cancellationToken) =>
        {
            if (query.Type is DnsQueryType.A)
                return Task.CompletedTask;

            chainStarted.TrySetResult();
            return gate.Task.WaitAsync(cancellationToken);
        };
        using var client = zones.CreateClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);

        var first = client.QueryAsync("www.example", DnsQueryType.A, cts.Token);
        await chainStarted.Task;
        var others = Enumerable.Range(0, 5).Select(_ => client.QueryAsync("www.example", DnsQueryType.A, XunitCancellationToken)).ToArray();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        gate.SetResult();

        Assert.All(await Task.WhenAll(others), response => Assert.Equal(DnssecValidationStatus.Secure, response.DnssecValidationResult.Status));
        Assert.Equal(2, zones.TakeQueries().Count(query => query.Name is "."));
    }

    // The test plays the validation in progress, whose result the validator waits for
    [Theory]
    [InlineData(null, DnssecValidationStatus.Secure, 3)]
    [InlineData(DnssecValidationIssueCode.QueryBudgetExceeded, DnssecValidationStatus.Secure, 3)]
    [InlineData(DnssecValidationIssueCode.ValidationLimitExceeded, DnssecValidationStatus.Secure, 3)]
    [InlineData(DnssecValidationIssueCode.ChainQueryFailed, DnssecValidationStatus.Indeterminate, 0)]
    public async Task ValidateAsync_UsesTheResultOfAValidationInProgressUnlessItReachedItsLimits(DnssecValidationIssueCode? issueCode, DnssecValidationStatus expectedStatus, int expectedQueries)
    {
        using var zones = new SignedZones(".", "example");
        var cache = new DnssecChainCache(zones.TrustAnchors);
        Assert.Null(cache.GetOrStart("", zones.TimeProvider.UtcNow, out var pending));
        Assert.Null(pending);

        var validation = zones.CreateValidator(cache).ValidateAsync(zones.CreateSignedAddressResponse("www.example", "example"), XunitCancellationToken);
        Assert.False(validation.IsCompleted);
        cache.Complete("", issueCode is null ? null : DnssecZoneResult.Indeterminate(new DnssecValidationIssue(issueCode.Value, "")), zones.TimeProvider.UtcNow);

        Assert.Equal(expectedStatus, (await validation).Status);
        Assert.HasCount(expectedQueries, zones.Queries);
    }

    [Fact]
    public void ChainCache_LimitsTheEntriesAndTheirLifetime()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var cache = new DnssecChainCache([]);
        Add("first", DnssecZoneResult.Secure("first", [], now.AddDays(30)));
        Add("second", DnssecZoneResult.Secure("second", [], now.AddDays(30)));
        for (var i = 0; i < DnssecChainCache.MaxEntries - 1; i++)
        {
            Assert.True(IsKept("first", now));
            Add(i.ToString(CultureInfo.InvariantCulture), DnssecZoneResult.Secure("", [], now.AddDays(30)));
        }

        Assert.Equal(DnssecChainCache.MaxEntries, cache.Count);
        Assert.True(IsKept("first", now));
        Assert.False(IsKept("second", now)); // The least recently used
        Assert.False(IsKept("first", now + DnssecChainCache.MaxEntryLifetime));

        Add("expired", DnssecZoneResult.Secure("expired", [], now));
        Assert.False(IsKept("expired", now));
        Add("bogus", DnssecZoneResult.From(DnssecValidationStatus.Bogus, [], now.AddDays(30)));
        Assert.False(IsKept("bogus", now));
        Add("large", DnssecZoneResult.Secure("large", [new DnsDnskeyRecord { PublicKey = new byte[DnssecChainCache.MaxKeySetLength + 1] }], now.AddDays(30)));
        Assert.False(IsKept("large", now));

        void Add(string name, DnssecZoneResult result)
        {
            Assert.Null(cache.GetOrStart(name, now, out var pending));
            Assert.Null(pending);
            cache.Complete(name, result, now);
        }

        bool IsKept(string name, DateTimeOffset time)
        {
            if (cache.GetOrStart(name, time, out _) is not null)
                return true;

            cache.Complete(name, result: null, time);
            return false;
        }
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
    public void GetSignedData_KeepsTheOctetsThatAreNotText()
    {
        AssertSignedDataEndsWith(DnsQueryType.TXT, new DnsTxtRecord { TextBytes = [new byte[] { 0xFF }, new byte[] { 0x41 }] }, "01FF0141");
        AssertSignedDataEndsWith(DnsQueryType.CAA, new DnsCaaRecord { Flags = 1, TagBytes = new byte[] { 0xFE }, ValueBytes = new byte[] { 0xE9, 0xFF } }, "0101FEE9FF");
        AssertSignedDataEndsWith(DnsQueryType.HINFO, new DnsHinfoRecord { CpuBytes = new byte[] { 0xFE }, OsBytes = new byte[] { 0xC3, 0xA9 } }, "01FE02C3A9");
        AssertSignedDataEndsWith(DnsQueryType.URI, new DnsUriRecord { Priority = 1, Weight = 2, TargetBytes = new byte[] { 0x41, 0xFF } }, "0001000241FF");

        // The validator does not use the original data of a NAPTR record, because its name must be in lowercase
        AssertSignedDataEndsWith(DnsQueryType.NAPTR, new DnsNaptrRecord
        {
            Order = 1,
            Preference = 2,
            FlagsBytes = new byte[] { 0xFD },
            ServicesBytes = new byte[] { 0xFC },
            RegexpBytes = new byte[] { 0x41, 0xFB },
            Replacement = "A",
        }, "0001000201FD01FC0241FB016100");

        static void AssertSignedDataEndsWith(DnsQueryType type, DnsRecord record, string expected)
        {
            record.Name = "example.com";
            record.RecordType = type;
            record.RecordClass = DnsQueryClass.IN;
            var signature = new DnsRrsigRecord { Name = "example.com", RecordType = DnsQueryType.RRSIG, TypeCovered = type, Labels = 2, SignerName = "example.com" };

            var signedData = Convert.ToHexString(DnssecCanonicalizer.GetSignedData([record], signature));

            Assert.EndsWith((expected.Length / 2).ToString("X4", CultureInfo.InvariantCulture) + expected, signedData);
        }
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

    public enum MixedZonesDenial
    {
        Nsec3NameError,
        NsecNameErrorWithNsec3Wildcard,
        Nsec3WildcardNoData,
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

        public required DnsResponseMessage OptInAnswerResponse { get; init; }

        public required DnsResponseMessage OptInAdditionalResponse { get; init; }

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

            // The OPT pseudo-record is never signed: it belongs to the additional section
            var opt = CreateRecord(new DnsOptRecord { UdpPayloadSize = 4096, DnssecOk = true }, "", DnsQueryType.OPT);
            opt.RecordClass = (DnsQueryClass)4096;
            opt.TimeToLive = 0x8000;
            var optInAnswerResponse = CreateMessage("www.example.com", DnsQueryType.A, [a, aSignature, opt]);
            var optInAdditionalResponse = CreateMessage("www.example.com", DnsQueryType.A, [a, aSignature]);
            optInAdditionalResponse.AdditionalRecords = [opt];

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
                OptInAnswerResponse = optInAnswerResponse,
                OptInAdditionalResponse = optInAdditionalResponse,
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

    private static DnsARecord CreateAddress(string name) => CreateRecord(new DnsARecord { Address = IPAddress.Parse("192.0.2.1") }, name, DnsQueryType.A);

    /// <summary>Creates keys that are not valid but have the key tag of another one: the tag is a sum of 16-bit words, whatever their order.</summary>
    private static IEnumerable<DnsDnskeyRecord> CreateKeysWithSameTag(DnsDnskeyRecord key, int count)
    {
        for (var i = 0; i < key.PublicKey.Length; i += 2)
        {
            for (var j = i + 2; j < key.PublicKey.Length; j += 2)
            {
                if (key.PublicKey.AsSpan(i, 2).SequenceEqual(key.PublicKey.AsSpan(j, 2)))
                    continue;

                if (count-- is 0)
                    yield break;

                var publicKey = key.PublicKey.ToArray();
                (publicKey[i], publicKey[j]) = (publicKey[j], publicKey[i]);
                (publicKey[i + 1], publicKey[j + 1]) = (publicKey[j + 1], publicKey[i + 1]);
                var result = CreateRecord(new DnsDnskeyRecord { Flags = key.Flags, Protocol = key.Protocol, Algorithm = key.Algorithm, PublicKey = publicKey }, key.Name, DnsQueryType.DNSKEY);
                Assert.Equal(DnssecCanonicalizer.ComputeKeyTag(key), DnssecCanonicalizer.ComputeKeyTag(result));
                yield return result;
            }
        }
    }

    /// <summary>Creates the records that prove that a name does not exist: one matches the zone, the others cover the next closer name and the wildcard of the zone.</summary>
    private static DnsNsec3Record[] CreateNsec3NameError(string zoneName, string nextCloser, int iterations, byte[] salt, int otherRecordCount = 0)
    {
        var parameters = new DnsNsec3Record { HashAlgorithm = 1, Iterations = (ushort)Math.Min(iterations, DnssecCanonicalizer.MaxNsec3Iterations), Salt = salt };
        var zoneHash = DnssecCanonicalizer.ComputeNsec3Hash(zoneName, parameters);
        var nextCloserHash = DnssecCanonicalizer.ComputeNsec3Hash(nextCloser, parameters);
        var wildcardHash = DnssecCanonicalizer.ComputeNsec3Hash("*." + zoneName, parameters);
        DnsNsec3Record[] records =
        [
            CreateNsec3(zoneName, zoneHash, Increment(zoneHash), flags: 0, [DnsQueryType.SOA, DnsQueryType.NS]),
            CreateNsec3(zoneName, Decrement(nextCloserHash), Increment(nextCloserHash), flags: 0, [DnsQueryType.A]),
            CreateNsec3(zoneName, Decrement(wildcardHash), Increment(wildcardHash), flags: 0, [DnsQueryType.A]),
            .. Enumerable.Range(1, otherRecordCount).Select(i => CreateNsec3(zoneName, [(byte)i, .. new byte[19]], [(byte)i, .. new byte[18], 1], flags: 0, [DnsQueryType.A])),
        ];
        foreach (var record in records)
        {
            record.Iterations = (ushort)iterations;
            record.Salt = salt;
        }

        return records;
    }

    /// <summary>Signed zones, whose parent is the closest of the zones above them. It answers the queries for their keys, and counts them.</summary>
    private sealed class SignedZones : IDisposable
    {
        private readonly Dictionary<string, (ECDsa Key, DnsDnskeyRecord Record)> _keys = [];
        private readonly Dictionary<QueryKey, DnsResponseMessage> _responses = [];

        public SignedZones(params string[] zoneNames)
        {
            foreach (var zoneName in zoneNames)
            {
                var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                var parameters = key.ExportParameters(includePrivateParameters: false);
                var record = CreateRecord(new DnsDnskeyRecord { Flags = 257, Protocol = 3, Algorithm = 13, PublicKey = [.. parameters.Q.X!, .. parameters.Q.Y!] }, zoneName, DnsQueryType.DNSKEY);
                var parent = zoneNames.TakeWhile(name => name != zoneName).LastOrDefault(name => DnssecCanonicalizer.IsAncestorOrEqual(name, zoneName));
                _keys.Add(zoneName, (key, record));
                SetKeys(zoneName, [record]);
                if (parent is not null)
                {
                    var ds = CreateDs(zoneName, record);
                    SetResponse(CreateMessage(zoneName, DnsQueryType.DS, [ds, Sign(parent, [ds])]));
                }
            }

            TrustAnchors = [CreateTrustAnchor(zoneNames[0])];
        }

        public MutableTimeProvider TimeProvider { get; } = new() { UtcNow = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) };

        public IReadOnlyList<DnssecTrustAnchor> TrustAnchors { get; set; }

        public List<QueryKey> Queries { get; } = [];

        public Func<QueryKey, CancellationToken, Task>? BeforeResponse { get; set; }

        public DnsDnskeyRecord GetKey(string zoneName) => _keys[zoneName].Record;

        public DnssecTrustAnchor CreateTrustAnchor(string zoneName)
        {
            var key = GetKey(DnssecCanonicalizer.ToDisplayName(zoneName));
            return new DnssecTrustAnchor(zoneName, DnssecCanonicalizer.ComputeKeyTag(key), key.Algorithm, 2, DnssecCanonicalizer.ComputeDigest(zoneName, key, digestType: 2));
        }

        public void SetKeys(string zoneName, IReadOnlyList<DnsDnskeyRecord> keys, uint originalTtl = 3600, TimeSpan? expiration = null)
        {
            SetResponse(CreateMessage(zoneName, DnsQueryType.DNSKEY, [.. keys, Sign(zoneName, keys, originalTtl, expiration)]));
        }

        public void SetResponse(DnsResponseMessage response)
        {
            _responses[new(DnssecCanonicalizer.ToDisplayName(response.Questions[0].Name), response.Questions[0].Type)] = response;
        }

        public DnsRrsigRecord Sign(string zoneName, IReadOnlyList<DnsRecord> rrset, uint originalTtl = 3600, TimeSpan? expiration = null)
        {
            var (key, record) = _keys[DnssecCanonicalizer.ToDisplayName(zoneName)];
            var signature = CreateRecord(
                new DnsRrsigRecord
                {
                    TypeCovered = rrset[0].RecordType,
                    Algorithm = record.Algorithm,
                    Labels = (byte)DnssecCanonicalizer.CountRrsigLabels(rrset[0].Name),
                    OriginalTtl = originalTtl,
                    SignatureExpiration = (uint)(TimeProvider.UtcNow + (expiration ?? TimeSpan.FromHours(2))).ToUnixTimeSeconds(),
                    SignatureInception = (uint)TimeProvider.UtcNow.AddHours(-1).ToUnixTimeSeconds(),
                    KeyTag = DnssecCanonicalizer.ComputeKeyTag(record),
                    SignerName = zoneName,
                },
                rrset[0].Name,
                DnsQueryType.RRSIG);
            signature.Signature = key.SignData(DnssecCanonicalizer.GetSignedData(rrset, signature), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return signature;
        }

        public DnsRecord[] SignEach(string zoneName, params IEnumerable<DnsRecord> records) => [.. records.SelectMany(record => new[] { record, Sign(zoneName, [record]) })];

        public DnsResponseMessage CreateSignedAddressResponse(string name, string zoneName) => CreateMessage(name, DnsQueryType.A, SignEach(zoneName, CreateAddress(name)));

        public DnssecValidator CreateValidator(DnssecChainCache? chainCache = null)
        {
            return new DnssecValidator((query, cancellationToken) => ResolveAsync(query.Questions[0], cancellationToken), TrustAnchors, TimeProvider, ednsUdpPayloadSize: 1232, chainCache);
        }

        public DnsClientOptions CreateClientOptions()
        {
            return new DnsClientOptions
            {
                DnssecValidationMode = DnssecValidationMode.Local,
                DnssecTrustAnchors = TrustAnchors,
                TimeProvider = TimeProvider,
                Timeout = TimeSpan.FromMinutes(2),
            };
        }

#pragma warning disable CA2000 // Dispose objects before losing scope - the client disposes its transport
        public DnsClient CreateClient(DnsClientOptions? options = null) => new(new Transport(this), DnsClientProtocol.Tcp, options ?? CreateClientOptions());
#pragma warning restore CA2000

        public QueryKey[] TakeQueries()
        {
            lock (Queries)
            {
                var result = Queries.ToArray();
                Queries.Clear();
                return result;
            }
        }

        public void Dispose()
        {
            foreach (var (key, _) in _keys.Values)
            {
                key.Dispose();
            }
        }

        private async Task<DnsResponseMessage> ResolveAsync(DnsQuestion question, CancellationToken cancellationToken)
        {
            var key = new QueryKey(DnssecCanonicalizer.ToDisplayName(question.Name), question.Type);
            lock (Queries)
            {
                Queries.Add(key);
            }

            if (BeforeResponse is not null)
            {
                await BeforeResponse(key, cancellationToken);
            }

            return _responses[key];
        }

        /// <summary>Sends the responses in wire format, so that each query gets its own records.</summary>
        private sealed class Transport(SignedZones zones) : IDnsTransport
        {
            public async Task<DnsTransportResponse> SendAsync(byte[] query, CancellationToken cancellationToken)
            {
                var response = await zones.ResolveAsync(DnsMessageEncoder.DecodeResponse(query).Questions[0], cancellationToken);
                return new DnsTransportResponse(Encode(query, response));
            }

            public void Dispose()
            {
            }

            private static byte[] Encode(byte[] query, DnsResponseMessage response)
            {
                using var writer = new DnsWireWriter(512);
                writer.WriteBytes(query.AsSpan(0, DnsTestMessages.GetQuestionSectionEnd(query)));
                writer.WriteUInt16At((ushort)(0x8180 | (ushort)response.Header.ResponseCode), 2); // QR + RD + RA + RCODE
                writer.WriteUInt16At((ushort)response.Answers.Count, 6);
                writer.WriteUInt16At((ushort)response.Authorities.Count, 8);
                writer.WriteUInt16At(0, 10);
                foreach (var record in response.Answers.Concat(response.Authorities))
                {
                    var data = DnssecCanonicalizer.GetCanonicalRData(record);
                    writer.WriteDomainName(record.Name);
                    writer.WriteUInt16((ushort)record.RecordType);
                    writer.WriteUInt16((ushort)record.RecordClass);
                    writer.WriteUInt32(record.TimeToLive);
                    writer.WriteUInt16((ushort)data.Length);
                    writer.WriteBytes(data);
                }

                return writer.ToArray();
            }
        }
    }

    private sealed class MutableTimeProvider : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; }

        public override DateTimeOffset GetUtcNow() => UtcNow;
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
        DnsRecord[] answers,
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
            AnswerCount = (ushort)answers.Length,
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
