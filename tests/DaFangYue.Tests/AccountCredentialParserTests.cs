using DaFangYue;
using Xunit;

namespace DaFangYue.Tests;

public class AccountCredentialParserTests
{
    [Fact]
    public void Parse_SupportsPasswordRecoveryAndVerificationUrlFormats()
    {
        var records = AccountCredentialParser.Parse("""
            first@example.com----pw-1----recovery@example.com
            second@example.com----pw-2----https://mail.example.test/message/2
            third@example.com----https://mail.example.test/message/3
            """);

        Assert.Equal(3, records.Count);
        Assert.Equal("pw-1", records[0].Password);
        Assert.Equal("recovery@example.com", records[0].RecoveryEmail);
        Assert.Equal("https://mail.example.test/message/2", records[1].VerificationUrl);
        Assert.Empty(records[2].Password);
        Assert.Equal("https://mail.example.test/message/3", records[2].VerificationUrl);
    }

    [Fact]
    public void Parse_MergesDuplicateRowsWithoutLosingRicherCredentials()
    {
        var records = AccountCredentialParser.Parse("""
            same@example.com
            SAME@example.com----pw----recovery@example.com
            same@example.com----https://mail.example.test/message/4
            """);

        var record = Assert.Single(records);
        Assert.Equal("same@example.com", record.Identifier);
        Assert.Equal("pw", record.Password);
        Assert.Equal("recovery@example.com", record.RecoveryEmail);
        Assert.Equal("https://mail.example.test/message/4", record.VerificationUrl);
    }

    [Fact]
    public void Parse_IgnoresCommentsAndMalformedRows()
    {
        var records = AccountCredentialParser.Parse("""
            # source note
            not-an-account
            valid@example.com----pw
            """);

        Assert.Single(records);
        Assert.Equal("valid@example.com", records[0].Identifier);
    }
}
