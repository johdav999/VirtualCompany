using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace VirtualCompany.Infrastructure.Companies;

public sealed partial class SharedAgentReasoningGateway
{
    private static async Task<HttpResponseMessage> StartAnswerStreamAsync(
        HttpClient client, CompletionRequest payload, CancellationToken ct)
    {
        payload.Stream = true;
        payload.StreamingOptions = new(IncludeUsage: true);
        using var request = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    internal static async Task<string?> ReadAnswerStreamAsync(
        HttpResponseMessage response, string answerProperty, Func<string, CancellationToken, Task> update,
        CancellationToken ct, Action<int, int>? recordUsage = null)
    {
        if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
            return null;

        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
        var result = new StringBuilder();
        string? lastAnswer = null;
        var finished = false;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
                continue;

            var data = line[5..].Trim();
            if (data == "[DONE]")
                return finished ? result.ToString() : null;

            using var chunk = JsonDocument.Parse(data);
            if (chunk.RootElement.TryGetProperty("error", out _))
                return null;
            if (recordUsage is not null && chunk.RootElement.TryGetProperty("usage", out var usage) &&
                usage.ValueKind == JsonValueKind.Object &&
                usage.TryGetProperty("prompt_tokens", out var prompt) && prompt.TryGetInt32(out var promptTokens) &&
                usage.TryGetProperty("completion_tokens", out var completion) && completion.TryGetInt32(out var completionTokens))
                recordUsage(promptTokens, completionTokens);
            if (!chunk.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                continue;

            var choice = choices[0];
            if (choice.TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String)
            {
                if (!reason.ValueEquals("stop"))
                    return null;
                finished = true;
            }

            if (!choice.TryGetProperty("delta", out var delta) || !delta.TryGetProperty("content", out var content) ||
                content.ValueKind != JsonValueKind.String)
                continue;

            result.Append(content.GetString());
            if (result.Length > 64_000)
                return null;

            var answer = ReadAnswerPrefix(result.ToString(), answerProperty);
            if (!string.IsNullOrWhiteSpace(answer) && answer != lastAnswer)
            {
                await update(answer, ct);
                lastAnswer = answer;
            }
        }

        // A dropped connection never turns a partial answer into a persisted success.
        return null;
    }

    internal static string? ReadAnswerPrefix(string json, string answerProperty)
    {
        try
        {
            var utf8 = Encoding.UTF8.GetBytes(json);
            var reader = new Utf8JsonReader(utf8, isFinalBlock: false, state: default);
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != 1 ||
                    !reader.ValueTextEquals(answerProperty))
                    continue;

                var start = (int)reader.BytesConsumed;
                if (reader.Read())
                    return reader.TokenType == JsonTokenType.String ? LimitPreview(reader.GetString()) : null;

                // The reader has recognized the top-level property, but its string is still arriving.
                var partial = Encoding.UTF8.GetString(utf8.AsSpan(start)).TrimStart();
                return LimitPreview(DecodePartialString(partial));
            }
        }
        catch (JsonException) { }
        catch (InvalidOperationException) { }
        return null;
    }

    private static string? DecodePartialString(string partial)
    {
        if (partial.Length == 0 || partial[0] != '"')
            return null;

        var end = 1;
        while (end < partial.Length)
        {
            if (partial[end] == '\\')
            {
                if (end + 1 == partial.Length)
                    break;
                var escapeLength = partial[end + 1] == 'u' ? 6 : 2;
                if (end + escapeLength > partial.Length)
                    break;
                if (escapeLength == 6 && ushort.TryParse(partial.AsSpan(end + 2, 4),
                    System.Globalization.NumberStyles.AllowHexSpecifier, null, out var value) && char.IsHighSurrogate((char)value))
                    escapeLength += 6;
                if (end + escapeLength > partial.Length)
                    break;
                end += escapeLength;
            }
            else
            {
                end++;
            }
        }

        return JsonSerializer.Deserialize<string>(partial[..end] + '"');
    }

    private static string? LimitPreview(string? value)
    {
        const int limit = CompanySharedAgentChatService.MaximumBodyLength;
        if (value is null || value.Length <= limit)
            return value;
        return value[..(char.IsHighSurrogate(value[limit - 1]) ? limit - 1 : limit)];
    }
}
