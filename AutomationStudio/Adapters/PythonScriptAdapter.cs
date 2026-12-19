using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using AutomationStudioWpf.Runtime;
using AutomationStudioWpf.Services;

namespace AutomationStudioWpf.Adapters;

public sealed class PythonScriptAdapter : IPythonScriptAdapter
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private readonly PythonEnvironmentService _environment;

    public PythonScriptAdapter()
        : this(PythonEnvironmentService.Shared)
    {
    }

    internal PythonScriptAdapter(PythonEnvironmentService environment)
    {
        _environment = environment;
    }

    public PythonScriptResult RunJsonScript(string scriptPath, object payload, TimeSpan timeout, CancellationToken ct)
    {
        PythonScriptResult TimedOut()
        {
            ct.ThrowIfCancellationRequested();
            _environment.ThrowIfProcessStartBlocked();
            return new(false, -1, "", "", "Python 脚本执行超时。") { TimedOut = true };
        }

        var deadline = new WaitDeadline(timeout);
        ct.ThrowIfCancellationRequested();
        _environment.ThrowIfProcessStartBlocked();
        if (timeout <= TimeSpan.Zero) return TimedOut();
        if (!File.Exists(scriptPath))
            return new PythonScriptResult(false, -1, string.Empty, string.Empty, $"Python 脚本不存在：{scriptPath}");

        // Only the bundled, known JSON-lines protocol is reusable. Other scripts
        // (including release probes) retain their independent one-shot lifetime.
        if (string.Equals(Path.GetFullPath(scriptPath),
                Path.Combine(ApplicationPaths.InstallRoot, "Python", "find_image.py"),
                StringComparison.OrdinalIgnoreCase))
            return _environment.Vision.Execute(scriptPath, payload, deadline, ct);

        string requestPath = Path.Combine(
            ApplicationPaths.PythonRequestDirectory,
            $"automation_studio_{Guid.NewGuid():N}.json");
        OwnedProcessHandle? ownedProcess = null;
        Process? process = null;
        Task<string>? outputTask = null;
        Task<string>? errorTask = null;
        bool preserveRequestFile = false;
        try
        {
            string request = JsonSerializer.Serialize(payload, JsonOptions);
            ct.ThrowIfCancellationRequested();
            if (deadline.Expired) return TimedOut();
            File.WriteAllText(requestPath, request, Utf8NoBom);
            string pythonExe = _environment.ValidatedPythonPath;
            var startInfo = new ProcessStartInfo
            {
                FileName = pythonExe,
                WorkingDirectory = Path.GetDirectoryName(pythonExe) ?? AppContext.BaseDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("-I");
            startInfo.ArgumentList.Add(scriptPath);
            startInfo.ArgumentList.Add(requestPath);

            ownedProcess = _environment.StartOwnedProcess(
                startInfo,
                $"Python 脚本：{Path.GetFileName(scriptPath)}", deadline, ct);
            process = ownedProcess.Process;
            outputTask = ownedProcess.StandardOutput!.ReadToEndAsync();
            errorTask = ownedProcess.StandardError!.ReadToEndAsync();
            if (!deadline.WaitFor(process.WaitForExit, ct, 100))
            {
                preserveRequestFile = !TerminateAndDrain(process, outputTask, errorTask);
                return TimedOut();
            }

            if (!PythonEnvironmentService.TryDrainOutput(outputTask, errorTask, deadline, ct, out string stdout, out string stderr))
            {
                preserveRequestFile = !TerminateAndDrain(process, outputTask, errorTask);
                if (deadline.Expired) return TimedOut();
                return new PythonScriptResult(false, -1, string.Empty, string.Empty,
                    "Python 输出流未能在限定时间内关闭。");
            }

            stderr = FilterBenignPythonStderr(stderr);
            ct.ThrowIfCancellationRequested();
            _environment.ThrowIfProcessStartBlocked();
            if (deadline.Expired) return TimedOut();
            bool success = process.ExitCode == 0;
            return new PythonScriptResult(success, process.ExitCode, stdout, stderr, success ? "Python 脚本执行完成。" : $"Python 脚本退出码 {process.ExitCode}");
        }
        catch (OperationCanceledException)
        {
            if (process is not null)
                preserveRequestFile = !TerminateAndDrain(process, outputTask, errorTask);
            throw;
        }
        catch (TimeoutException)
        {
            return TimedOut();
        }
        catch (Win32Exception)
        {
            if (process is not null)
                preserveRequestFile = !TerminateAndDrain(process, outputTask, errorTask);
            ct.ThrowIfCancellationRequested();
            _environment.ThrowIfProcessStartBlocked();
            _environment.Invalidate();
            return new PythonScriptResult(false, -1, string.Empty, string.Empty, "未找到 Python 环境。");
        }
        catch (Exception ex)
        {
            if (process is not null)
                preserveRequestFile = !TerminateAndDrain(process, outputTask, errorTask);
            ct.ThrowIfCancellationRequested();
            _environment.ThrowIfProcessStartBlocked();
            return new PythonScriptResult(false, -1, string.Empty, string.Empty, ex.Message);
        }
        finally
        {
            if (process is not null && !HasExited(process))
                preserveRequestFile = !TerminateAndDrain(process, outputTask, errorTask);
            ownedProcess?.Dispose();
            if (ownedProcess is null)
                process?.Dispose();
            if (!preserveRequestFile)
            {
                try { if (File.Exists(requestPath)) File.Delete(requestPath); } catch { }
            }
            else
            {
                Logging.Logger.Error($"Python 子进程未能终止，已保留请求文件：{requestPath}");
            }
        }
    }

    private static bool TerminateAndDrain(Process process, Task<string>? outputTask, Task<string>? errorTask)
    {
        bool processExited = PythonEnvironmentService.TerminateProcess(process);
        bool outputDrained = WaitForDrain(outputTask, TimeSpan.FromSeconds(2));
        bool errorDrained = WaitForDrain(errorTask, TimeSpan.FromSeconds(2));
        return processExited && outputDrained && errorDrained && HasExited(process);
    }

    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static bool WaitForDrain(Task<string>? task, TimeSpan timeout)
    {
        if (task is null)
            return true;

        try
        {
            return task.Wait(timeout);
        }
        catch
        {
            return false;
        }
    }

    private static string FilterBenignPythonStderr(string stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr))
            return string.Empty;

        var lines = stderr
            .Split(["\r\n", "\n"], StringSplitOptions.None)
            .Where(line => !line.Contains("libpng warning: iCCP: known incorrect sRGB profile", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return string.Join(Environment.NewLine, lines).Trim();
    }
}
