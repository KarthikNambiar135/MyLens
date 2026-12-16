using System.Globalization;
using System.Text;
using MyLens.Services;

namespace MyLens.Tests;

public class LensRequestBuilderTests
{
    [Fact]
    public void ResolveGoogleHlTag_UsesCultureOrFallsBackToEn()
    {
        Assert.Equal("en-IN", LensRequestBuilder.ResolveGoogleHlTag(CultureInfo.GetCultureInfo("en-IN")));
        Assert.Equal("en", LensRequestBuilder.ResolveGoogleHlTag(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void BuildUploadUrl_IncludesVerifiedParametersAndClampsViewport()
    {
        string url = LensRequestBuilder.BuildUploadUrl(1797342727882, "en-IN", 200, 300);
        Assert.StartsWith("https://lens.google.com/v3/upload?", url);
        Assert.Contains("ep=gsbubb", url);
        Assert.Contains("st=1797342727882", url);
        Assert.Contains("hl=en-IN", url);
        Assert.Contains("vpw=360", url);
        Assert.Contains("vph=640", url);
    }

    [Fact]
    public void BuildMultipartPostRequest_HasZeroBomStrictCrlfAndRequiredFields()
    {
        byte[] fakeJpg = { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46 };
        var (stream, headers) = LensRequestBuilder.BuildMultipartPostRequest(fakeJpg, 640, 480);
        using (stream)
        {
            Assert.Equal(0, stream.Position);
            byte[] raw = stream.ToArray();
            // First two bytes must be "--" (ASCII 0x2D, 0x2D), never UTF-8 BOM (0xEF, 0xBB, 0xBF)
            Assert.Equal((byte)'-', raw[0]);
            Assert.Equal((byte)'-', raw[1]);

            string text = Encoding.UTF8.GetString(raw);
            Assert.Contains("name=\"encoded_image\"; filename=\"snip.jpg\"\r\n", text);
            Assert.Contains("Content-Type: image/jpeg\r\n\r\n", text);
            Assert.Contains("name=\"processed_image_dimensions\"\r\n\r\n640,480\r\n", text);
            Assert.Contains("multipart/form-data; boundary=", headers);
        }
    }

    [Theory]
    [InlineData("https://consent.google.com/m?continue=...", "", "", LensGateKind.Consent)]
    [InlineData("https://www.google.com/sorry/index?continue=...", "", "", LensGateKind.CaptchaOrUnusualTraffic)]
    [InlineData("https://www.google.com/search?q=x", "", "Our systems have detected unusual traffic from your computer network", LensGateKind.CaptchaOrUnusualTraffic)]
    [InlineData("https://www.google.com/search?vsrid=abc&udm=26", "Google Search", "Visual matches", LensGateKind.None)]
    public void DetectGateKind_DetectsConsentAndCaptcha(string url, string title, string snippet, LensGateKind expected)
    {
        Assert.Equal(expected, LensRequestBuilder.DetectGateKind(url, title, snippet));
    }

    [Theory]
    [InlineData("https://www.google.com/search?vsrid=abc", true, false, NavigationFailureKind.None)]
    [InlineData("https://www.google.com/search?vsrid=abc", false, true, NavigationFailureKind.SupersededRedirect)]
    [InlineData("https://www.google.com/search?vsrid=abc", false, false, NavigationFailureKind.NetworkError)]
    [InlineData("https://lens.google.com/v3/upload?ep=gsbubb", false, true, NavigationFailureKind.NetworkError)]
    [InlineData("https://lens.google.com/v3/upload?ep=gsbubb", false, false, NavigationFailureKind.NetworkError)]
    public void ClassifyNavigationFailure_DistinguishesSeiRedirectFromRealErrors(
        string url, bool isSuccess, bool isSupersededCode, NavigationFailureKind expected)
    {
        Assert.Equal(expected, LensRequestBuilder.ClassifyNavigationFailure(url, isSuccess, isSupersededCode));
    }
}
