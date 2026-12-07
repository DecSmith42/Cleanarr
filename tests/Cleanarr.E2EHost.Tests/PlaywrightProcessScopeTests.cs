using Atom;

namespace Cleanarr.E2EHost.Tests;

/// <summary>
///     The selection behind Atom's Playwright cleanup (<c>_atom/PlaywrightProcessScope.cs</c>, compiled into this project):
///     it must stop only drivers from this checkout's E2E build output, never another worktree's.
/// </summary>
public sealed class PlaywrightProcessScopeTests
{
    private const string WindowsBin = @"C:\Repos\Cleanarr\tests\Cleanarr.E2E.Tests\bin";
    private const string LinuxBin = "/home/runner/work/Cleanarr/tests/Cleanarr.E2E.Tests/bin";

    [Theory]
    [InlineData(@"C:\Repos\Cleanarr\tests\Cleanarr.E2E.Tests\bin\Debug\net11.0\.playwright\node\win32_x64\node.exe")]
    [InlineData(@"C:\Repos\Cleanarr\tests\Cleanarr.E2E.Tests\bin\Release\net11.0\.playwright\node\win32_arm64\node.exe")]
    [InlineData("C:/Repos/Cleanarr/tests/Cleanarr.E2E.Tests/bin/Debug/net11.0/.playwright/node/win32_x64/node.exe")]
    [InlineData(@"c:\repos\cleanarr\TESTS\Cleanarr.E2E.Tests\BIN\Debug\net11.0\.Playwright\node\win32_x64\node.exe")]
    public void A_driver_in_this_checkouts_build_output_is_owned_on_Windows(string path) =>
        Assert.True(PlaywrightProcessScope.IsOwnedDriver(path, WindowsBin, ignoreCase: true));

    [Fact]
    public void A_driver_in_this_checkouts_build_output_is_owned_on_Linux() =>
        Assert.True(PlaywrightProcessScope.IsOwnedDriver(
            $"{LinuxBin}/Debug/net11.0/.playwright/node/linux-x64/node",
            LinuxBin,
            ignoreCase: false));

    [Fact]
    public void A_trailing_separator_on_the_owned_directory_makes_no_difference() =>
        Assert.True(PlaywrightProcessScope.IsOwnedDriver(
            @"C:\Repos\Cleanarr\tests\Cleanarr.E2E.Tests\bin\Debug\net11.0\.playwright\node\win32_x64\node.exe",
            WindowsBin + @"\",
            ignoreCase: true));

    [Theory]
    // A nested git worktree's driver, seen from the main checkout: the main root is a prefix, but not the bin folder.
    [InlineData(
        @"C:\Repos\Cleanarr\.claude\worktrees\other\tests\Cleanarr.E2E.Tests\bin\Debug\net11.0\.playwright\node\win32_x64\node.exe")]
    // A sibling checkout whose name extends this one's.
    [InlineData(@"C:\Repos\Cleanarr-2\tests\Cleanarr.E2E.Tests\bin\Debug\net11.0\.playwright\node\win32_x64\node.exe")]
    // A sibling folder whose name extends the bin folder's.
    [InlineData(@"C:\Repos\Cleanarr\tests\Cleanarr.E2E.Tests\bin2\Debug\net11.0\.playwright\node\win32_x64\node.exe")]
    // Chromium from the machine-wide cache: reached only through its driver's process tree.
    [InlineData(@"C:\Users\someone\AppData\Local\ms-playwright\chromium-1200\chrome-win\chrome.exe")]
    // Node from this build output but not Playwright's.
    [InlineData(@"C:\Repos\Cleanarr\tests\Cleanarr.E2E.Tests\bin\Debug\net11.0\tools\node.exe")]
    // A folder that only starts with the driver folder's name.
    [InlineData(@"C:\Repos\Cleanarr\tests\Cleanarr.E2E.Tests\bin\Debug\net11.0\.playwright-old\node.exe")]
    // A system-wide Node.
    [InlineData(@"C:\Program Files\nodejs\node.exe")]
    public void Anything_else_is_not_owned_on_Windows(string path) =>
        Assert.False(PlaywrightProcessScope.IsOwnedDriver(path, WindowsBin, ignoreCase: true));

    [Fact]
    public void Case_differences_are_not_owned_where_the_file_system_is_case_sensitive() =>
        Assert.False(PlaywrightProcessScope.IsOwnedDriver(
            "/home/runner/work/cleanarr/tests/Cleanarr.E2E.Tests/bin/Debug/net11.0/.playwright/node/linux-x64/node",
            LinuxBin,
            ignoreCase: false));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void An_unreadable_path_is_not_owned(string? path) =>
        Assert.False(PlaywrightProcessScope.IsOwnedDriver(path, WindowsBin, ignoreCase: true));

    [Fact]
    public void A_blank_owned_directory_owns_nothing() =>
        Assert.False(PlaywrightProcessScope.IsOwnedDriver(
            @"C:\Repos\Cleanarr\tests\Cleanarr.E2E.Tests\bin\Debug\net11.0\.playwright\node\win32_x64\node.exe",
            " ",
            ignoreCase: true));
}
