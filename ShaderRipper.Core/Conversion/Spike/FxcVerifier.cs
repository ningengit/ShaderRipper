using System.Text;
using System.Text.RegularExpressions;

namespace ShaderRipper.Core.Conversion.Spike;

/// <summary>
/// Recompiles converted HLSL output with Windows SDK fxc.exe for Stage 4a quality verification.
/// Compilation alone does not prove semantic/functional equivalence with the original shader.
/// </summary>
public static partial class FxcVerifier
{
    public static async Task<FxcCompileResult> CompileAsync(
        string fxcPath,
        string hlsl,
        string targetProfile,
        string entryPoint,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(fxcPath) || !File.Exists(fxcPath))
        {
            return new FxcCompileResult(false, targetProfile, entryPoint, null, $"fxc.exe not found at '{fxcPath}'.", "missing_fxc");
        }

        if (string.IsNullOrWhiteSpace(hlsl))
        {
            return new FxcCompileResult(false, targetProfile, entryPoint, null, "Empty HLSL input.", "empty_hlsl");
        }

        string stem = $"sr_fxc_{Guid.NewGuid():N}";
        string tempHlsl = Path.Combine(Path.GetTempPath(), stem + ".hlsl");
        string tempDxbc = Path.Combine(Path.GetTempPath(), stem + ".dxbc");

        try
        {
            await File.WriteAllTextAsync(tempHlsl, hlsl, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken).ConfigureAwait(false);

            ExternalProcessResult res = await ExternalProcessRunner.RunAsync(
                fxcPath,
                ["/nologo", "/T", targetProfile, "/E", entryPoint, "/Fo", tempDxbc, tempHlsl],
                ExternalProcessRunner.DefaultTimeout,
                cancellationToken).ConfigureAwait(false);

            string errText = string.Join(Environment.NewLine,
                new[] { res.StdErr?.Trim(), res.StdOut?.Trim(), res.ExceptionMessage }.Where(s => !string.IsNullOrWhiteSpace(s)));

            if (res.Succeeded && File.Exists(tempDxbc))
            {
                byte[] dxbc = await File.ReadAllBytesAsync(tempDxbc, cancellationToken).ConfigureAwait(false);
                return new FxcCompileResult(true, targetProfile, entryPoint, dxbc, errText, null);
            }

            return new FxcCompileResult(
                false,
                targetProfile,
                entryPoint,
                null,
                errText,
                ClassifyFxcError(errText, res.TimedOut));
        }
        finally
        {
            TryDeleteFile(tempHlsl);
            TryDeleteFile(tempDxbc);
        }
    }

    public static string ClassifyFxcError(string stderr, bool timedOut = false)
    {
        if (timedOut)
        {
            return "timeout";
        }

        if (string.IsNullOrWhiteSpace(stderr))
        {
            return "fxc_unknown_failure";
        }

        Match codeMatch = FxcErrorCodeRegex().Match(stderr);
        string code = codeMatch.Success ? codeMatch.Groups[1].Value : "";
        string msg = codeMatch.Success ? codeMatch.Groups[2].Value.Trim() : stderr.Split('\n')[0].Trim();
        if (msg.Length > 72)
        {
            msg = msg[..69] + "...";
        }

        return string.IsNullOrEmpty(code) ? msg : $"{code}: {msg}";
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore temp cleanup failure.
        }
    }

    [GeneratedRegex(@"error\s+(X\d+):\s*([^\r\n]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex FxcErrorCodeRegex();
}
