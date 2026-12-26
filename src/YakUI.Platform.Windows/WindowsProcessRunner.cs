using System.Diagnostics;
using System.Text;
using YakUI.Core.Platform;

namespace YakUI.Platform.Windows;

/// <summary>
/// Запуск процессов. Вывод читается байтами: корректный UTF-8 — как UTF-8, иначе — в OEM-кодировке консоли
/// (cp866 у русской Windows): так yak 0.13 (.NET Framework) пишет сообщения об ошибках (п. 12б 0.4.8).
/// </summary>
public sealed class WindowsProcessRunner : IProcessRunner
{
    static WindowsProcessRunner() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    /// <summary>Байты вывода → текст: строгий UTF-8, при ошибке — OEM-кодовая страница (иначе cp866).</summary>
    public static string Decode(byte[] bytes, int? oemCodePage = null)
    {
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            int cp;
            try
            {
                cp = oemCodePage ?? (int)GetOEMCP();
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                cp = 866;
            }

            try
            {
                return Encoding.GetEncoding(cp).GetString(bytes);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException)
            {
                return Encoding.UTF8.GetString(bytes);
            }
        }
    }

    private static async Task<string> ReadAllAsync(Stream s)
    {
        using var ms = new MemoryStream();
        await s.CopyToAsync(ms).ConfigureAwait(false);
        return Decode(ms.ToArray());
    }

    public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default) =>
        RunInAsync(fileName, arguments, Path.GetDirectoryName(fileName) ?? Environment.CurrentDirectory, timeout, cancellationToken);

    public async Task<ProcessResult> RunInAsync(string fileName, IReadOnlyList<string> arguments, string workingDirectory, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
        };
        foreach (var a in arguments)
            psi.ArgumentList.Add(a);

        var sw = Stopwatch.StartNew();
        using var process = new Process { StartInfo = psi };
        process.Start();
        process.StandardInput.Close(); // yak не должен ждать ввода

        var stdout = ReadAllAsync(process.StandardOutput.BaseStream);
        var stderr = ReadAllAsync(process.StandardError.BaseStream);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            timedOut = !cancellationToken.IsCancellationRequested;
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // процесс уже завершился
            }

            if (!timedOut)
                throw;
        }

        var outText = await stdout.ConfigureAwait(false);
        var errText = await stderr.ConfigureAwait(false);
        sw.Stop();

        return new ProcessResult(timedOut ? -1 : process.ExitCode, outText, errText, sw.Elapsed, timedOut);
    }
}
