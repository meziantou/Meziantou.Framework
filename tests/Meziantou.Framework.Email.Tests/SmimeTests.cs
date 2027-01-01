using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Meziantou.Framework.Email.Tests;

/// <summary>Checks the signatures and decrypts the S/MIME messages written by the MIME writer and signed or encrypted with the CMS of .NET.</summary>
public sealed class SmimeTests
{
    private static readonly X509Certificate2 Alice = CreateCertificate("alice@example.com");
    private static readonly X509Certificate2 Bob = CreateCertificate("bob@example.com");

    [Fact]
    public void Usage_Snippet()
    {
        var bytes = ToBytes(Encrypt(Sign(CreateBody("Hello"), Alice), Bob));
        var certificate = Bob;

        #region Smime_Usage
        var message = MimeMessage.Load(bytes);
        Assert.Equal(SmimeFormat.Encrypted, Smime.GetFormat(message.Body));

        // Decrypt with the certificate of the recipient, which has its private key
        var decrypted = Smime.Decrypt(message.Body, [certificate]);
        Assert.Equal(SmimeFormat.ClearSigned, Smime.GetFormat(decrypted));

        // Check the signature: verifySignatureOnly does not check the chain of the certificate
        var signed = Smime.Verify(decrypted, verifySignatureOnly: true);
        Assert.True(signed.IsValid);
        Assert.Equal("alice@example.com", signed.Signatures.Single().Certificate?.GetNameInfo(X509NameType.EmailName, forIssuer: false));
        Assert.Equal("Hello", ((MimePart)signed.Content).GetText().TrimEnd());
        #endregion
    }

    [Fact]
    public void ClearSigned_Valid()
    {
        var message = MimeMessage.Load(ToBytes(Sign(CreateBody("Signed content\r\nwith two lines"), Alice)));
        Assert.Equal(SmimeFormat.ClearSigned, Smime.GetFormat(message.Body));
        var result = Smime.Verify(message.Body, verifySignatureOnly: true);
        Assert.True(result.IsValid);
        var signature = Assert.Single(result.Signatures);
        Assert.Null(signature.Error);
        Assert.Equal(Alice.Thumbprint, signature.Certificate?.Thumbprint);
        Assert.Equal("2.16.840.1.101.3.4.2.1", signature.DigestAlgorithm);
        Assert.NotNull(signature.SigningTime);
        Assert.Equal("Signed content\r\nwith two lines", ((MimePart)result.Content).GetText().TrimEnd());

        // The certificate is self-signed: its chain is not trusted
        var trusted = Smime.Verify(message.Body);
        Assert.False(trusted.IsValid);
        Assert.NotNull(trusted.Signatures.Single().Error);
    }

    [Fact]
    public void WeakAlgorithms()
    {
        var signature = Smime.Verify(Sign(CreateBody("Hello"), Alice), verifySignatureOnly: true).Signatures.Single();
        Assert.False(signature.HasWeakAlgorithms);
        Assert.Empty(signature.WeakAlgorithms);

        using var key = RSA.Create(1024);
        var now = DateTimeOffset.UtcNow;
        using var certificate = new CertificateRequest("CN=Weak signer", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        var cms = new SignedCms(new ContentInfo(ToEntityBytes(CreateBody("Hello"))), detached: false);
        cms.ComputeSignature(new CmsSigner(certificate) { DigestAlgorithm = new Oid("1.3.14.3.2.26") });
        signature = Smime.Verify(CreatePkcs7Mime("signed-data", cms.Encode()), verifySignatureOnly: true).Signatures.Single();
        Assert.True(signature.IsValid, signature.Error);
        Assert.True(signature.HasWeakAlgorithms);
        Assert.Equal(["SHA-1 digest", "RSA key of 1024 bits"], signature.WeakAlgorithms);
    }

    [Fact]
    public void ClearSigned_Modified()
    {
        var bytes = ToBytes(Sign(CreateBody("Pay 100 EUR"), Alice));
        var text = Encoding.ASCII.GetString(bytes);
        Assert.Contains("Pay 100 EUR", text, StringComparison.Ordinal);
        var message = MimeMessage.Load(Encoding.ASCII.GetBytes(text.Replace("Pay 100 EUR", "Pay 900 EUR", StringComparison.Ordinal)));
        var result = Smime.Verify(message.Body, verifySignatureOnly: true);
        Assert.False(result.IsValid);
        Assert.NotNull(result.Signatures.Single().Error);
    }

    [Fact]
    public void ClearSigned_LineFeeds()
    {
        // A message stored with LF line breaks (an mbox file on Unix) is checked in its canonical form, with CRLF
        var text = Encoding.ASCII.GetString(ToBytes(Sign(CreateBody("Line 1\r\nLine 2"), Alice))).Replace("\r\n", "\n", StringComparison.Ordinal);
        var message = MimeMessage.Load(Encoding.ASCII.GetBytes(text));
        Assert.True(Smime.Verify(message.Body, verifySignatureOnly: true).IsValid);
    }

    [Fact]
    public void ClearSigned_WhiteSpaceAfterBoundary()
    {
        // [RFC 2046] 5.1.1 allows white space after a boundary delimiter, which the signature covers
        var content = "Content-Type: multipart/mixed; boundary=inner\r\n\r\n--inner \r\nContent-Type: text/plain\r\n\r\nSigned\r\n--inner--\t\r\n"u8.ToArray();
        var cms = new System.Security.Cryptography.Pkcs.SignedCms(new System.Security.Cryptography.Pkcs.ContentInfo(content), detached: true);
        cms.ComputeSignature(new System.Security.Cryptography.Pkcs.CmsSigner(Alice));
        var signature = Convert.ToBase64String(cms.Encode());
        var text = "From: alice@example.com\r\nMIME-Version: 1.0\r\nContent-Type: multipart/signed; protocol=\"application/pkcs7-signature\"; micalg=sha-256; boundary=outer\r\n\r\n" +
            "--outer \r\n" + Encoding.ASCII.GetString(content) + "\r\n--outer\r\nContent-Type: application/pkcs7-signature; name=smime.p7s\r\nContent-Transfer-Encoding: base64\r\n\r\n" + signature + "\r\n--outer--\r\n";
        var message = MimeMessage.Load(Encoding.ASCII.GetBytes(text));
        var result = Smime.Verify(message.Body, verifySignatureOnly: true);
        Assert.True(result.IsValid);
        Assert.Equal("Signed", ((MimePart)((MimeMultipart)result.Content).Parts.Single()).GetText());
    }

    [Fact]
    public void ClearSigned_PreambleAndEpilogue()
    {
        var signed = Sign(CreateBody("Signed"), Alice);
        signed.Preamble = "This is an S/MIME signed message"u8.ToArray();
        signed.Epilogue = "epilogue"u8.ToArray();
        var message = MimeMessage.Load(ToBytes(signed));
        Assert.True(Smime.Verify(message.Body, verifySignatureOnly: true).IsValid);
        Assert.Equal("Signed", message.TextBody);
    }

    [Theory]
    [InlineData("Content-Type: text/plain\r\n\r\nHello")]
    [InlineData("Content-Type: multipart/mixed; boundary=inner\r\n\r\n--inner\r\n\r\nhi\r\n--inner--\r\n")]
    [InlineData("Content-Type: multipart/mixed; boundary=inner\r\n\r\n\r\n--inner\r\n\r\nhi\r\n--inner--\r\n")]
    [InlineData("Content-Type: message/rfc822\r\n\r\nContent-Type: text/plain\r\nSubject: x\r\n\r\nhi")]
    [InlineData("Content-Type: message/rfc822\r\nContent-Transfer-Encoding: 7bit\r\n\r\nSubject: x\r\n\r\nhi")]
    public void ClearSigned_WrittenAndReadAgain(string content)
    {
        var cms = new SignedCms(new ContentInfo(Encoding.ASCII.GetBytes(content)), detached: true);
        cms.ComputeSignature(CreateSigner(Alice));
        var text = "Subject: Signed\r\nContent-Type: multipart/signed; protocol=\"application/pkcs7-signature\"; micalg=sha-256; boundary=outer\r\n\r\n--outer\r\n" + content
            + "\r\n--outer\r\nContent-Type: application/pkcs7-signature\r\nContent-Transfer-Encoding: base64\r\n\r\n" + Convert.ToBase64String(cms.Encode()) + "\r\n--outer--\r\n";
        var message = MimeMessage.Load(Encoding.ASCII.GetBytes(text));
        Assert.True(Smime.Verify(message.Body, verifySignatureOnly: true).IsValid);
        Assert.True(Smime.Verify(MimeMessage.Load(message.ToByteArray()).Body, verifySignatureOnly: true).IsValid);

        // A header added to the message does not change its signed content
        message.Headers.Add("X-Note", "added");
        var copy = MimeMessage.Load(message.ToByteArray());
        Assert.Equal("added", copy.Headers["X-Note"]);
        Assert.True(Smime.Verify(copy.Body, verifySignatureOnly: true).IsValid);
    }

    [Fact]
    public void ClearSigned_OtherParts()
    {
        // RFC 1847 2.1: the signature covers only the first part, a client could show the others with it
        var signed = Sign(CreateBody("Signed"), Alice);
        var html = new MimePart();
        html.SetText("<p>Not signed</p>", "html");
        signed.Parts.Add(html);
        Assert.Throws<InvalidEmailDataException>(() => Smime.Verify(MimeMessage.Load(ToBytes(signed)).Body, verifySignatureOnly: true));

        signed.Parts.RemoveAt(1);
        Assert.Throws<InvalidEmailDataException>(() => Smime.Verify(MimeMessage.Load(ToBytes(signed)).Body, verifySignatureOnly: true));

        signed.Parts.RemoveAt(1);
        Assert.Throws<InvalidEmailDataException>(() => Smime.Verify(MimeMessage.Load(ToBytes(signed)).Body, verifySignatureOnly: true));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("1.3.6.1.5.5.7.3.4", true)]
    [InlineData("2.5.29.37.0", true)]
    [InlineData("1.3.6.1.5.5.7.3.1", false)]
    [InlineData("1.3.6.1.5.5.7.3.1,1.3.6.1.5.5.7.3.4", true)]
    public void Verify_ChainPolicy_ExtendedKeyUsage(string? usages, bool isValid)
    {
        using var certificate = CreateCertificate("alice@example.com", usages);
        var policy = CreateChainPolicy(certificate);
        foreach (var body in new MimeEntity[] { Sign(CreateBody("Signed"), certificate), SignOpaque(CreateBody("Signed"), certificate) })
        {
            var message = MimeMessage.Load(ToBytes(body));
            Assert.True(Smime.Verify(message.Body, verifySignatureOnly: true).IsValid);
            var result = Smime.Verify(message.Body, policy);
            Assert.Equal(isValid, result.IsValid);
            Assert.Equal(isValid, result.Signatures.Single().Error is null);

            // Another root, and the one of the system
            Assert.False(Smime.Verify(message.Body, CreateChainPolicy(Bob)).IsValid);
            Assert.False(Smime.Verify(message.Body).IsValid);
        }

        Assert.Empty(policy.ExtraStore);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("1.3.6.1.5.5.7.3.4", true)]
    [InlineData("2.5.29.37.0", true)]
    [InlineData("1.3.6.1.5.5.7.3.1", false)]
    [InlineData("1.3.6.1.5.5.7.3.1,1.3.6.1.5.5.7.3.4", true)]
    public void Verify_ChainPolicy_ExtendedKeyUsageOfTheAuthority(string? usages, bool isValid)
    {
        // An authority for web servers cannot issue the certificate of an email signer
        var start = DateTimeOffset.UtcNow.AddDays(-10);
        var end = DateTimeOffset.UtcNow.AddDays(30);
        using var rootKey = RSA.Create(2048);
        using var root = CreateRequest("CN=Root", rootKey, isAuthority: true, usages: null).CreateSelfSigned(start, end);
        using var authorityKey = RSA.Create(2048);
        using var authorityCertificate = CreateRequest("CN=Authority", authorityKey, isAuthority: true, usages).Create(root, start, end, [1]);
        using var authority = authorityCertificate.CopyWithPrivateKey(authorityKey);
        using var signerKey = RSA.Create(2048);
        using var signerCertificate = CreateRequest("E=alice@example.com, CN=Alice", signerKey, isAuthority: false, "1.3.6.1.5.5.7.3.4").Create(authority, start, end, [2]);
        using var signer = signerCertificate.CopyWithPrivateKey(signerKey);
        using var certificate = LoadCertificate(signer);

        var message = MimeMessage.Load(ToBytes(Sign(CreateBody("Signed"), certificate)));
        var policy = CreateChainPolicy(root);
        var signature = Assert.Single(Smime.Verify(message.Body, policy, [authorityCertificate]).Signatures);
        Assert.Equal(isValid, signature.Error is null);
        Assert.Empty(policy.ApplicationPolicy);

        // The policy already has the usage
        policy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.4"));
        Assert.Equal(isValid, Smime.Verify(message.Body, policy, [authorityCertificate]).IsValid);
        Assert.HasCount(1, policy.ApplicationPolicy);

        // The policy ignores the usages
        policy.VerificationFlags |= X509VerificationFlags.IgnoreWrongUsage;
        Assert.True(Smime.Verify(message.Body, policy, [authorityCertificate]).IsValid);

        static CertificateRequest CreateRequest(string subject, RSA key, bool isAuthority, string? usages)
        {
            var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(isAuthority, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(isAuthority ? X509KeyUsageFlags.KeyCertSign : X509KeyUsageFlags.DigitalSignature, critical: true));
            if (usages is not null)
            {
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([.. usages.Split(',').Select(usage => new Oid(usage))], critical: false));
            }

            return request;
        }
    }

    [Fact]
    public void Verify_ChainPolicy_KeyUsageAndValidity()
    {
        using var encryptionOnly = CreateCertificate("alice@example.com", keyUsages: X509KeyUsageFlags.KeyEncipherment);
        Assert.False(Smime.Verify(MimeMessage.Load(ToBytes(Sign(CreateBody("Signed"), encryptionOnly))).Body, CreateChainPolicy(encryptionOnly)).IsValid);

        using var nonRepudiation = CreateCertificate("alice@example.com", keyUsages: X509KeyUsageFlags.NonRepudiation);
        Assert.True(Smime.Verify(MimeMessage.Load(ToBytes(Sign(CreateBody("Signed"), nonRepudiation))).Body, CreateChainPolicy(nonRepudiation)).IsValid);

        using var expired = CreateCertificate("alice@example.com", notAfter: DateTimeOffset.UtcNow.AddDays(-2));
        var result = Smime.Verify(MimeMessage.Load(ToBytes(Sign(CreateBody("Signed"), expired))).Body, CreateChainPolicy(expired));
        Assert.False(result.IsValid);
        Assert.NotEmpty(result.Signatures.Single().Error!);

        // The date of the policy is used
        var policy = CreateChainPolicy(expired);
        policy.VerificationTimeIgnored = false;
        policy.VerificationTime = DateTime.UtcNow.AddDays(-5);
        Assert.True(Smime.Verify(MimeMessage.Load(ToBytes(Sign(CreateBody("Signed"), expired))).Body, policy).IsValid);
    }

    [Fact]
    public void Verify_Sender_Snippet()
    {
        var bytes = ToBytes(Sign(CreateBody("Hello"), Alice));
        var chainPolicy = CreateChainPolicy(Alice);

        #region Smime_VerifySender
        var message = MimeMessage.Load(bytes);

        // The policy tells which roots are trusted, and whether the revocation is checked
        var signed = Smime.Verify(message.Body, chainPolicy);
        Assert.True(signed.IsValid);

        // The signature does not cover the headers: check that the signer is the sender the message shows
        var sender = message.From.Single();
        Assert.All(signed.Signatures, signature => Assert.True(signature.MatchesAddress(sender)));

        // Only this content is signed
        Assert.Equal("Hello", ((MimePart)signed.Content).GetText());
        #endregion

        var signature = Assert.Single(signed.Signatures);
        Assert.Equal(["alice@example.com"], signature.EmailAddresses);
        Assert.True(signature.MatchesAddress(new MailboxAddress("Other name", "Alice@Example.com")));
        Assert.False(signature.MatchesAddress(new MailboxAddress("alice@example.com", "mallory@example.com")));
    }

    [Fact]
    public void EmailAddresses_SubjectAndAlternativeNames()
    {
        using var certificate = CreateCertificate("alice@example.com", subject: "E=alice@example.org, CN=Alice");
        var signature = Assert.Single(Smime.Verify(MimeMessage.Load(ToBytes(Sign(CreateBody("Hello"), certificate))).Body, verifySignatureOnly: true).Signatures);
        Assert.Equal(["alice@example.com", "alice@example.org"], signature.EmailAddresses);
        Assert.True(signature.MatchesAddress(new MailboxAddress(null, "alice@example.org")));

        using var withoutAddress = CreateCertificate(email: null, subject: "CN=alice@example.com");
        signature = Assert.Single(Smime.Verify(MimeMessage.Load(ToBytes(Sign(CreateBody("Hello"), withoutAddress))).Body, verifySignatureOnly: true).Signatures);
        Assert.Empty(signature.EmailAddresses);
        Assert.False(signature.MatchesAddress(new MailboxAddress(null, "alice@example.com")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Verify_MalformedOrUnsupportedCms_ReturnsAnError(bool malformedKey)
    {
        var body = CreateBody("Hello");
        var signed = Sign(body, Alice);
        var signature = (MimePart)signed.Parts[1];
        var content = signature.GetContent();
        if (malformedKey)
        {
            // The public key of the certificate is not a SEQUENCE
            var index = content.AsSpan().IndexOf(Alice.PublicKey.EncodedKeyValue.RawData);
            Assert.True(index > 0);
            content[index] = 0x31;
        }
        else
        {
            // SHA-256 becomes SHAKE256, which .NET does not support for a signature
            ReadOnlySpan<byte> sha256 = [0x60, 0x86, 0x48, 0x01, 0x65, 0x03, 0x04, 0x02, 0x01];
            for (var index = content.AsSpan().IndexOf(sha256); index >= 0; index = content.AsSpan().IndexOf(sha256))
            {
                content[index + 8] = 0x0C;
            }
        }

        signature.SetContent(content);
        foreach (var verifySignatureOnly in new[] { true, false })
        {
            var result = Smime.Verify(MimeMessage.Load(ToBytes(signed)).Body, verifySignatureOnly);
            Assert.False(result.IsValid);
            Assert.NotNull(Assert.Single(result.Signatures).Error);
        }

        Assert.False(Smime.Verify(MimeMessage.Load(ToBytes(signed)).Body, CreateChainPolicy(Alice)).IsValid);
    }

    [Fact]
    public void ClearSigned_OutlookItem_KeepsTheSignature()
    {
        // [MS-OXOSMIME] 2.1.3.1: the only attachment of the item is the multipart/signed
        var item = MsgFile.Load(MsgFile.ToByteArray(CreateSignedItem("Signed content")));
        var email = EmailMessage.FromMapi(item);
        Assert.Equal("multipart/signed", Assert.Single(email.Attachments).ContentType);
        var message = MimeMessage.Load(email.ToMime().ToByteArray());
        Assert.Equal("Signed", message.Subject);
        Assert.Equal(SmimeFormat.ClearSigned, Smime.GetFormat(message.Body));
        var result = Smime.Verify(message.Body, verifySignatureOnly: true);
        Assert.True(result.IsValid);
        Assert.Equal("Signed content", message.TextBody);
        Assert.Single(message.Headers, header => header.Name.Equals("MIME-Version", StringComparison.OrdinalIgnoreCase));

        // The signature does not cover a modified model
        email.TextBody = "Modified";
        message = MimeMessage.Load(email.ToMime().ToByteArray());
        Assert.Equal(SmimeFormat.None, Smime.GetFormat(message.Body));
        Assert.Equal("Modified", message.TextBody);
        Assert.Single(message.Attachments);

        email = EmailMessage.FromMapi(item);
        email.Attachments.Add(new EmailAttachment { FileName = "a.txt", ContentType = "text/plain", Content = "a"u8.ToArray() });
        Assert.HasCount(2, MimeMessage.Load(email.ToMime().ToByteArray()).Attachments);
    }

    private static MapiMessageBuilder CreateSignedItem(string text)
    {
        var entity = Encoding.ASCII.GetString(ToEntityBytes(Sign(CreateBody(text), Alice)));
        var email = new EmailMessage { Subject = "Signed", TextBody = text, From = new MailboxAddress("Alice", "alice@example.com") };
        email.Attachments.Add(new EmailAttachment { FileName = "smime.p7m", ContentType = "multipart/signed", Content = Encoding.ASCII.GetBytes("MIME-Version: 1.0\r\n" + entity) });
        var builder = email.ToMapiBuilder();
        builder.MessageClass = "IPM.Note.SMIME.MultipartSigned";
        return builder;
    }

    [Fact]
    public void OpaqueSigned_Valid()
    {
        var message = MimeMessage.Load(ToBytes(SignOpaque(CreateBody("Opaque"), Alice)));
        Assert.Equal(SmimeFormat.OpaqueSigned, Smime.GetFormat(message.Body));
        var result = Smime.Verify(message.Body, verifySignatureOnly: true);
        Assert.True(result.IsValid);
        Assert.Equal("Opaque", ((MimePart)result.Content).GetText().TrimEnd());
    }

    [Fact]
    public void Encrypted_WrongCertificate()
    {
        var message = MimeMessage.Load(ToBytes(Encrypt(CreateBody("Secret"), Bob)));
        Assert.Throws<CryptographicException>(() => Smime.Decrypt(message.Body, [Alice]));
        Assert.Equal("Secret", ((MimePart)Smime.Decrypt(message.Body, [Bob])).GetText().TrimEnd());
    }

    [Theory]
    [InlineData("2.16.840.1.101.3.4.1.42")] // AES-256
    [InlineData("1.2.840.113549.3.7")] // Triple DES
    public void Encrypted_InvalidKey_AllTheFailuresHaveTheSameMessage(string algorithm)
    {
        using var publicKey = Bob.GetRSAPublicKey()!;
        var cms = new EnvelopedCms(new ContentInfo(ToEntityBytes(CreateBody("Secret"))), new AlgorithmIdentifier(new Oid(algorithm)));
        cms.Encrypt(new CmsRecipient(Bob));
        var content = cms.Encode();
        var read = new EnvelopedCms();
        read.Decode(content);
        var encryptedKey = read.RecipientInfos[0].EncryptedKey;
        var offset = content.AsSpan().IndexOf(encryptedKey);

        // The message of a content encrypted for somebody else
        var expected = Assert.Throws<CryptographicException>(() => Smime.Decrypt(CreatePkcs7Mime("enveloped-data", content), [Alice])).Message;
        foreach (var length in (int[])[0, 1, 7, 11])
        {
            publicKey.Encrypt(new byte[length], RSAEncryptionPadding.Pkcs1).CopyTo(content, offset);
            Assert.Equal(expected, Assert.Throws<CryptographicException>(() => Smime.Decrypt(CreatePkcs7Mime("enveloped-data", content), [Bob])).Message);
        }

        // Windows uses the first bytes of a key that is too long
        foreach (var length in (int[])[40, 200])
        {
            publicKey.Encrypt(new byte[length], RSAEncryptionPadding.Pkcs1).CopyTo(content, offset);
            AssertNotDecrypted();
        }

        // The last byte of an encrypted key is changed: its padding is not valid, and the key used instead is random
        encryptedKey[^1] ^= 1;
        encryptedKey.CopyTo(content, offset);
        AssertNotDecrypted();

        // With a wrong key of a valid length, one time in 256 the padding of the content is valid, and it decrypts to something else
        void AssertNotDecrypted()
        {
            try
            {
                var entity = Smime.Decrypt(CreatePkcs7Mime("enveloped-data", content), [Bob]);
                Assert.DoesNotContain("Secret", Encoding.Latin1.GetString(ToEntityBytes(entity)));
            }
            catch (CryptographicException ex)
            {
                Assert.Equal(expected, ex.Message);
            }
            catch (InvalidEmailDataException)
            {
            }
        }
    }

    [Fact]
    public void Format_WithoutSmimeType()
    {
        // RFC 8551 3.2.2: without smime-type, the type of the CMS content tells the structure
        var message = MimeMessage.Load(ToBytes(Encrypt(CreateBody("Secret"), Bob)));
        var contentType = message.Body.ContentType;
        contentType.Parameters.Remove("smime-type");
        message.Body.ContentType = contentType;
        Assert.Equal(SmimeFormat.Encrypted, Smime.GetFormat(message.Body));
    }

    [Fact]
    public void NotSmime()
    {
        var message = MimeMessage.Load("From: a@example.com\r\nContent-Type: multipart/signed; protocol=\"application/pgp-signature\"; boundary=b\r\n\r\n--b\r\n\r\nx\r\n--b\r\nContent-Type: application/pgp-signature\r\n\r\ny\r\n--b--\r\n"u8.ToArray());
        Assert.Equal(SmimeFormat.None, Smime.GetFormat(message.Body));
        Assert.Throws<InvalidOperationException>(() => Smime.Verify(message.Body));
        Assert.Throws<InvalidOperationException>(() => Smime.Decrypt(message.Body, [Bob]));

        var malformed = MimeMessage.Load("Content-Type: application/pkcs7-mime; smime-type=signed-data\r\nContent-Transfer-Encoding: base64\r\n\r\nAAAA\r\n"u8.ToArray());
        Assert.Equal(SmimeFormat.OpaqueSigned, Smime.GetFormat(malformed.Body));
        Assert.Throws<InvalidEmailDataException>(() => Smime.Verify(malformed.Body));
    }

    private static MimePart CreateBody(string text)
    {
        var part = new MimePart();
        part.SetText(text);
        part.ContentTransferEncoding = "7bit";
        return part;
    }

    private static MimeMultipart Sign(MimeEntity body, X509Certificate2 certificate)
    {
        var cms = new SignedCms(new ContentInfo(ToEntityBytes(body)), detached: true);
        cms.ComputeSignature(CreateSigner(certificate));
        var signature = new MimePart { ContentType = new MimeContentType("application", "pkcs7-signature") { Name = "smime.p7s" } };
        signature.SetContent(cms.Encode());
        signature.ContentTransferEncoding = "base64";

        var signed = new MimeMultipart("signed");
        var contentType = signed.ContentType;
        contentType.Parameters["protocol"] = "application/pkcs7-signature";
        contentType.Parameters["micalg"] = "sha-256";
        signed.ContentType = contentType;
        signed.Parts.Add(body);
        signed.Parts.Add(signature);
        return signed;
    }

    private static MimePart SignOpaque(MimeEntity body, X509Certificate2 certificate)
    {
        var cms = new SignedCms(new ContentInfo(ToEntityBytes(body)), detached: false);
        cms.ComputeSignature(CreateSigner(certificate));
        return CreatePkcs7Mime("signed-data", cms.Encode());
    }

    private static MimePart Encrypt(MimeEntity body, X509Certificate2 certificate)
    {
        var cms = new EnvelopedCms(new ContentInfo(ToEntityBytes(body)));
        cms.Encrypt(new CmsRecipient(certificate));
        return CreatePkcs7Mime("enveloped-data", cms.Encode());
    }

    private static CmsSigner CreateSigner(X509Certificate2 certificate)
    {
        var signer = new CmsSigner(certificate) { DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1") };
        signer.SignedAttributes.Add(new Pkcs9SigningTime());
        return signer;
    }

    private static MimePart CreatePkcs7Mime(string smimeType, byte[] content)
    {
        var contentType = new MimeContentType("application", "pkcs7-mime") { Name = "smime.p7m" };
        contentType.Parameters["smime-type"] = smimeType;
        var part = new MimePart { ContentType = contentType };
        part.SetContent(content);
        part.ContentTransferEncoding = "base64";
        return part;
    }

    private static byte[] ToEntityBytes(MimeEntity entity)
    {
        using var stream = new MemoryStream();
        entity.WriteTo(stream);
        return stream.ToArray();
    }

    private static byte[] ToBytes(MimeEntity body)
    {
        var message = new MimeMessage
        {
            From = [new MailboxAddress("Alice", "alice@example.com")],
            To = [new MailboxAddress("Bob", "bob@example.com")],
            Subject = "S/MIME",
            Body = body,
        };
        return message.ToByteArray();
    }

    private static X509ChainPolicy CreateChainPolicy(X509Certificate2 root) => new()
    {
        TrustMode = X509ChainTrustMode.CustomRootTrust,
        CustomTrustStore = { root },
        RevocationMode = X509RevocationMode.NoCheck,
    };

    private static X509Certificate2 CreateCertificate(string? email, string? extendedKeyUsages = null, X509KeyUsageFlags keyUsages = X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, DateTimeOffset? notAfter = null, string? subject = null)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(subject ?? "CN=" + email, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(keyUsages, critical: false));
        if (extendedKeyUsages is not null)
        {
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([.. extendedKeyUsages.Split(',').Select(oid => new Oid(oid))], critical: false));
        }

        if (email is not null)
        {
            var alternativeNames = new SubjectAlternativeNameBuilder();
            alternativeNames.AddDnsName("example.com");
            alternativeNames.AddEmailAddress(email);
            request.CertificateExtensions.Add(alternativeNames.Build());
        }

        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-10), notAfter ?? DateTimeOffset.UtcNow.AddDays(30));
        return LoadCertificate(certificate);
    }

    private static X509Certificate2 LoadCertificate(X509Certificate2 certificate)
    {
        // macOS does not support EphemeralKeySet: the key goes to a temporary keychain instead
        var keyStorageFlags = OperatingSystem.IsMacOS() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet;
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx, "test"), "test", keyStorageFlags);
    }
}
