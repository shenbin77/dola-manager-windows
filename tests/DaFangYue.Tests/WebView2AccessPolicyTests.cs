using System;
using System.Runtime.InteropServices;
using Xunit;

namespace DaFangYue.Tests;

public class WebView2AccessPolicyTests
{
    [Fact]
    public void DisposedWebView_IsRecoverableStaleState()
    {
        Assert.True(WebView2AccessPolicy.IsTransientAccessException(new ObjectDisposedException("WebView2")));
    }

    [Fact]
    public void InvalidWebViewResourceState_IsRecoverableStaleState()
    {
        var error = new COMException("invalid state", unchecked((int)0x8007139F));
        Assert.True(WebView2AccessPolicy.IsTransientAccessException(error));
    }
}
