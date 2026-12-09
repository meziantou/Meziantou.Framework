using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Http.Htpasswd.Benchmarks;

// One successful login: the password is checked against an entry of each crypt format, with the default number of rounds
[MemoryDiagnoser]
public class VerifyCredentialsBenchmark
{
    private HtpasswdFile _file = null!;
    private string _password = null!;

    [Params("apr1", "md5", "sha256", "sha512")]
    public string Format { get; set; } = null!;

    [GlobalSetup]
    public void Setup()
    {
        _file = HtpasswdFile.Parse("""
            apr1:$apr1$salt1234$k3J5yKYW6TlGmTytnkXbQ0
            md5:$1$salt1234$HJCsv4hSeVLHo3hVyl4nh0
            sha256:$5$rounds=5000$toolongsaltstrin$Un/5jzAHMgOGZ5.mWJpuVolil07guHPvOW8mGRcvxa5
            sha512:$6$rounds=5000$toolongsaltstrin$lQ8jolhgVRVhY4b5pZKaysCLi0QBxGoNeKQzQ3glMhwllF7oGDZxUhx1yxdYcz/e1JSbq3y6JMxxl8audkUEm0
            """);

        _password = Format.StartsWith("sha", StringComparison.Ordinal) ? "This is just a test" : "password";
        if (!_file.VerifyCredentials(Format, _password))
            throw new InvalidOperationException($"The password of {Format} does not verify");
    }

    [Benchmark]
    public bool VerifyCredentials() => _file.VerifyCredentials(Format, _password);
}
