using DaFangYue;
using Microsoft.Web.WebView2.Core;
using System;
using System.Threading.Tasks;
using Xunit;

namespace DaFangYue.Tests;

public class DolaConsentHelperTests
{
	private static void SetExecutor(string? returns) =>
		DolaConsentHelper.ScriptExecutor = (_, _) => Task.FromResult<string?>(returns);

	private static void ResetExecutor() => DolaConsentHelper.ScriptExecutor = null;

	[Fact]
	public async Task NullWebView2_WithoutExecutor_ReturnsFalse()
	{
		ResetExecutor();
		Assert.False(await DolaConsentHelper.TryDismissConsentAsync(null));
	}

	[Fact]
	public async Task Dismissed_ReturnsTrue()
	{
		SetExecutor("DISMISSED:确定");
		try { Assert.True(await DolaConsentHelper.TryDismissConsentAsync(null)); }
		finally { ResetExecutor(); }
	}

	[Fact]
	public async Task None_ReturnsFalse()
	{
		SetExecutor("NONE:0:5");
		try { Assert.False(await DolaConsentHelper.TryDismissConsentAsync(null)); }
		finally { ResetExecutor(); }
	}

	[Fact]
	public async Task Error_ReturnsFalse()
	{
		SetExecutor("ERROR:boom");
		try { Assert.False(await DolaConsentHelper.TryDismissConsentAsync(null)); }
		finally { ResetExecutor(); }
	}

	[Fact]
	public async Task NullOrEmpty_ReturnsFalse()
	{
		SetExecutor(null);
		try { Assert.False(await DolaConsentHelper.TryDismissConsentAsync(null)); }
		finally { ResetExecutor(); }
		SetExecutor("");
		try { Assert.False(await DolaConsentHelper.TryDismissConsentAsync(null)); }
		finally { ResetExecutor(); }
	}

	[Fact]
	public async Task ExecutorThrows_ReturnsFalse()
	{
		DolaConsentHelper.ScriptExecutor = (_, _) => throw new InvalidOperationException("webview gone");
		try { Assert.False(await DolaConsentHelper.TryDismissConsentAsync(null)); }
		finally { ResetExecutor(); }
	}
}
