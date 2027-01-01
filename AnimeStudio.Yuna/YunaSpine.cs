using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using System.Buffers.Binary;

namespace AnimeStudio.Yuna;

public static class YunaSpine
{
    // Camera, anchor and shake skeletons legitimately contain no textured attachments.
    // Classify the data, not the file name: visual skeletons must still resolve their atlas.
    public static bool RequiresAtlas(JsonNode root) => root["skins"]?.AsArray()
        .Any(skin => skin?["attachments"]?.AsObject().Any(slot => slot.Value?.AsObject()
            .Any(attachment => (attachment.Value?["type"]?.GetValue<string>() ?? "region") is "region" or "mesh" or "linkedmesh") == true) == true) == true;

    public static async Task<string> ConvertToJsonAsync(byte[] input, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        byte[] decompressed = YunaTexture.Decompress(input);
        if (decompressed.Length < 106) throw new InvalidDataException("SCSP 헤더가 올바르지 않습니다.");
        if (!decompressed.AsSpan(8, 4).SequenceEqual("scsp"u8))
        {
            long start = (long)BinaryPrimitives.ReadUInt32LittleEndian(decompressed) + 8;
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(decompressed.AsSpan(4));
            if (start <= decompressed.Length && length <= decompressed.Length - start)
            {
                string? legacy = Encoding.UTF8.GetString(decompressed, (int)start, (int)Math.Min(length, 256)).Split('\0')
                    .FirstOrDefault(s => s.StartsWith("2.1.", StringComparison.Ordinal) && s.EndsWith(".scsp", StringComparison.Ordinal));
                if (legacy != null) throw new NotSupportedException($"구형 Spine {legacy[..^5]} SCSP입니다. 현재 프리뷰는 Spine 3.8을 지원합니다.");
            }
            throw new InvalidDataException("SCSP 헤더가 올바르지 않습니다.");
        }
        string converter = Path.Combine(AppContext.BaseDirectory, "Yuna", "SmithStudio.YunaConvert.exe");
        if (!File.Exists(converter)) throw new FileNotFoundException("Yuna 변환기가 없습니다. Yuna 네이티브 빌드를 먼저 실행하세요.", converter);
        string temporary = Path.Combine(Path.GetTempPath(), "SmithStudio-Yuna-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        using var process = new Process();
        try
        {
            string source = Path.Combine(temporary, "input.scsp"), target = Path.Combine(temporary, "output.json");
            await File.WriteAllBytesAsync(source, decompressed, token);
            process.StartInfo = new(converter) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, WorkingDirectory = temporary };
            process.StartInfo.ArgumentList.Add(source); process.StartInfo.ArgumentList.Add(target);
            process.Start(); var error = process.StandardError.ReadToEndAsync(token);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new IOException("SCSP 변환 제한 시간(30초)을 초과했습니다."); }
            if (process.ExitCode != 0) throw new InvalidDataException("SCSP 변환 실패: " + await error);
            if (!File.Exists(target) || new FileInfo(target).Length > 64 * 1024 * 1024) throw new InvalidDataException("SCSP 변환 결과 크기가 올바르지 않습니다.");
            string json = await File.ReadAllTextAsync(target, token);
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("bones", out var bones) || bones.GetArrayLength() == 0) throw new InvalidDataException("Spine 본 데이터가 없습니다.");
            return json;
        }
        finally
        {
            if (process.IdOrZero() != 0 && !process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
            Directory.Delete(temporary, recursive: true);
        }
    }
    private static int IdOrZero(this Process process) { try { return process.Id; } catch (InvalidOperationException) { return 0; } }
}
