using PcDoctor.Core.Security;

namespace PcDoctor.Core.Tests.ActionLog;

/// <summary>Stage 1.2.2: подробности записей журнала хранятся в JSON — секреты в JSON-свойствах тоже маскируются.</summary>
public class SecretRedactorJsonTests
{
    [Theory]
    [InlineData("""{"token":"abc123"}""", """{"token":"***"}""")]
    [InlineData("""{"Password": "p@ss \"quoted\" word"}""", """{"Password": "***"}""")]
    [InlineData("""{"api_key":12345,"n":1}""", """{"api_key":"***","n":1}""")]
    [InlineData("""{"client-secret":"x","removed":3}""", """{"client-secret":"***","removed":3}""")]
    [InlineData("""{"auth":true}""", """{"auth":"***"}""")]
    public void JsonProperties_AreMasked(string input, string expected) =>
        Assert.Equal(expected, SecretRedactor.Redact(input));

    [Theory]
    [InlineData("""{"removed":312,"bytes":61087727}""")]
    [InlineData("""{"source":"RunUser","Name":"OneDrive"}""")]
    [InlineData("""{"tokens_used":5,"passive":"yes"}""")]
    [InlineData("""{"deleted":0}""")]
    public void OrdinaryJson_IsUnchanged(string input) =>
        Assert.Equal(input, SecretRedactor.Redact(input));

    [Theory]
    [InlineData("""{"token":"abc"}""")]
    [InlineData("app.exe --password secret /token:xyz")]
    [InlineData("https://user:pw@host/path")]
    public void Redaction_IsIdempotent(string input)
    {
        var once = SecretRedactor.Redact(input);

        Assert.Equal(once, SecretRedactor.Redact(once));
    }
}
