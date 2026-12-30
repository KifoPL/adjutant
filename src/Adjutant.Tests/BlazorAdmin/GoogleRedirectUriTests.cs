using Adjutant.Core.Configuration;
using Adjutant.HttpServer.Admin;
using Microsoft.AspNetCore.Http;

namespace Adjutant.Tests.BlazorAdmin;

/// <summary>Google compares the redirect address with the registered one, including the port.</summary>
[TestClass]
public class GoogleRedirectUriTests
{
    [TestMethod]
    [DataRow("localhost:8080", null, "http://localhost:8080/callback")]
    [DataRow("localhost", null, "http://localhost/callback")]
    [DataRow("localhost:8080", "https://mail.example.com/", "https://mail.example.com/callback")]
    public void BuildRedirectUri_KeepsThePort(string host, string? externalBaseUrl, string expected)
    {
        var request = new DefaultHttpContext().Request;
        request.Scheme = "http";
        request.Host = new HostString(host);

        Assert.AreEqual(expected, AdminEndpoints.BuildRedirectUri(
            request, "/callback", new AdjutantConfiguration { ExternalBaseUrl = externalBaseUrl }));
    }
}
