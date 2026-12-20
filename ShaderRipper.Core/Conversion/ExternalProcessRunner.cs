using System.Diagnostics;
using System.Text;

namespace ShaderRipper.Core.Conversion;

public sealed record ExternalProcessResult(
    int ExitCode,
    string StdOut,
    string StdErr,
    bool TimedOut,
    string? ExceptionMessage)
{
    public bool Succeeded => ExceptionMessage is null && !TimedOut && ExitCode == 0;
}

/// <summary>
/// Executes external shader toolchain processes with asynchronous stdout/stderr capture,
/// bounded execution timeout (default 30 s), and cancellation support.
/// </summary>
public static class ExternalProcessRunner
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    public static async Task<ExternalProcessResult> RunAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return new ExternalProcessResult(-1, string.Empty, string.Empty, false, $"Executable not found: '{executablePath}'");
        }

        TimeSpan effectiveTimeout = timeout ?? DefaultTimeout;
        var psi = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (string arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        try
        {
            using var process = new Process { StartInfo = psi };
            if (!process.Start())
            {
                string startErr = $"Failed to start '{executablePath}'.";
                if (OperatingSystem.IsMacOS())
                {
                    startErr += $" macOS quarantine hint: run \"xattr -d com.apple.quarantine \\\"{executablePath}\\\"\" in Terminal and retry.";
                }
                return new ExternalProcessResult(-1, string.Empty, string.Empty, false, startErr);
            }

            Task<string> stdOutTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            Task<string> stdErrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

            using var timeoutCts = new CancellationTokenSource(effectiveTimeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            bool timedOut = false;
            try
            {
                await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                timedOut = true;
                TryKillTree(process);
            }
            catch (OperationCanceledException)
            {
                TryKillTree(process);
                throw;
            }

            string stdOut = await stdOutTask.ConfigureAwait(false);
            string stdErr = await stdErrTask.ConfigureAwait(false);
            int exitCode = timedOut ? -1 : process.ExitCode;

            return new ExternalProcessResult(
                exitCode,
                stdOut,
                stdErr,
                timedOut,
                timedOut ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Process '{Path.GetFileName(executablePath)}' timed out after {effectiveTimeout.TotalSeconds:0.#}s.") : null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ExternalProcessResult(-1, string.Empty, string.Empty, false, FormatLaunchError(executablePath, ex, OperatingSystem.IsMacOS()));
        }
    }

    public static string FormatLaunchError(string executablePath, Exception ex, bool isMacOs)
    {
        if (isMacOs)
        {
            return $"{ex.Message} macOS quarantine hint: run \"xattr -d com.apple.quarantine \\\"{executablePath}\\\"\" in Terminal and retry.";
        }
        return ex.Message;
    }

    private static void TryKillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best-effort process cleanup on timeout/cancellation.
        }
    }
}
