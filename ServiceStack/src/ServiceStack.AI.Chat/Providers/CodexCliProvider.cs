using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using ServiceStack.Text;

namespace ServiceStack.AI;

/// <summary>
/// Codex Provider using local `codex` CLI to make use of an existing ChatGPT/Codex subscription
/// (port of CodexProviderCli in llms/extensions/providers/codex.py).
/// Uses the same models as the "openai" provider. Falls back to the OpenAI-compatible HTTP API
/// when `codex` is not in PATH and an API key is configured.
/// </summary>
public class CodexCliProvider : OpenAiCompatibleProvider
{
    static readonly HashSet<string> EffortLevels = new(StringComparer.OrdinalIgnoreCase)
        { "none", "minimal", "low", "medium", "high", "xhigh" };

    public override string Sdk => "@ai-sdk/codex-cli";

    protected virtual string? FindExecutable() => CliExecutable.FindInPath("codex");
    bool UseCli => FindExecutable() != null;

    public override void Populate(JsonObject kwargs)
    {
        kwargs["api"] ??= "https://api.openai.com/v1";
        // Inherit the "openai" provider's models unless explicitly configured
        if (kwargs.GetObject("models") is not { Count: > 0 }
            && Feature?.ProviderModels.GetObject("openai")?.GetObject("models") is { } openAiModels)
        {
            kwargs["models"] = openAiModels.Clone();
        }
        base.Populate(kwargs);
        if (UseCli)
        {
            foreach (var model in Models.Values)
                model["tool_call"] = false;
        }
    }

    public override string? Validate()
    {
        if (UseCli)
            return null;
        if (!string.IsNullOrEmpty(ApiKey))
            return null;
        return $"Provider '{Name}' requires 'codex' in PATH";
    }

    public override string? ProviderModel(string model)
    {
        var resolved = base.ProviderModel(model);
        if (resolved != null)
            return resolved;
        var prefix = Id + "/";
        return model.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? model[prefix.Length..] : null;
    }

    static string ExtractContent(JsonNode? content, string? workdir, List<string> imagePaths, List<string> fileAttachments)
    {
        if (content is JsonValue v && v.TryGetValue<string>(out var s))
            return s;
        if (content is not JsonArray arr)
            return content?.ToString() ?? "";

        var parts = new List<string>();
        foreach (var item in arr)
        {
            if (item is JsonValue sv && sv.TryGetValue<string>(out var text))
            {
                parts.Add(text);
                continue;
            }
            if (item is not JsonObject obj)
                continue;

            var type = obj.GetString("type");
            var nextIdx = imagePaths.Count + fileAttachments.Count + 1;
            if (type is "text" or "input_text" && obj.GetString("text") is { Length: > 0 } t)
            {
                parts.Add(t);
            }
            else if (type == "image_url" && obj.GetObject("image_url") is { } img && workdir != null)
            {
                var (raw, mime) = GoogleCliProvider.DecodeDataUri(img.GetString("url"), "image/png");
                if (raw != null)
                {
                    var name = $"attachment_{nextIdx}.{GoogleCliProvider.MimeToExt(mime, "png")}";
                    var path = Path.Combine(workdir, name);
                    File.WriteAllBytes(path, raw);
                    imagePaths.Add(path);
                    parts.Add($"[Attached image: {name} ({mime})]");
                }
            }
            else if (type == "input_audio" && obj.GetObject("input_audio") is { } audio && workdir != null)
            {
                var fmt = (audio.GetString("format") ?? "wav").Trim().TrimStart('.').ToLowerInvariant();
                if (fmt.Length == 0) fmt = "wav";
                var (raw, mime) = GoogleCliProvider.DecodeDataUri(audio.GetString("data"), $"audio/{fmt}");
                if (raw != null)
                {
                    var name = $"attachment_{nextIdx}.{GoogleCliProvider.MimeToExt(mime, fmt)}";
                    File.WriteAllBytes(Path.Combine(workdir, name), raw);
                    fileAttachments.Add(name);
                    parts.Add($"[Attached audio: {name} ({mime})]");
                }
            }
            else if (type == "file" && obj.GetObject("file") is { } fileObj && workdir != null)
            {
                var (raw, mime) = GoogleCliProvider.DecodeDataUri(fileObj.GetString("file_data"), "application/octet-stream");
                if (raw != null)
                {
                    var orig = fileObj.GetString("filename") ?? "";
                    var dot = orig.LastIndexOf('.');
                    var ext = dot >= 0
                        ? Regex.Replace(orig[(dot + 1)..].ToLowerInvariant(), "[^a-z0-9]", "")
                        : GoogleCliProvider.MimeToExt(mime, "bin");
                    var name = $"attachment_{nextIdx}.{(ext.Length > 0 ? ext : "bin")}";
                    File.WriteAllBytes(Path.Combine(workdir, name), raw);
                    fileAttachments.Add(name);
                    parts.Add($"[Attached file: {name} ({mime})]");
                }
            }
        }
        return string.Join("\n", parts);
    }

    /// <summary>Fold the conversation into a single prompt; returns materialized image paths to pass via --image</summary>
    public static (string Prompt, List<string> ImagePaths) BuildPrompt(JsonArray? messages, string? workdir = null)
    {
        var systemParts = new List<string>();
        var conversation = new List<(string Role, string Text)>();
        var imagePaths = new List<string>();
        var fileAttachments = new List<string>();
        foreach (var node in messages ?? [])
        {
            if (node is not JsonObject msg)
                continue;
            var role = msg.GetString("role") ?? "user";
            var text = ExtractContent(msg["content"], workdir, imagePaths, fileAttachments).Trim();
            if (text.Length == 0)
                continue;
            if (role is "system" or "developer")
                systemParts.Add(text);
            else
                conversation.Add((role, text));
        }

        var lastUserIdx = -1;
        for (var i = conversation.Count - 1; i >= 0; i--)
        {
            if (conversation[i].Role == "user")
            {
                lastUserIdx = i;
                break;
            }
        }

        var sections = new List<string>();
        if (systemParts.Count > 0)
            sections.Add("System instructions:\n" + string.Join("\n\n", systemParts));

        if (lastUserIdx < 0)
        {
            if (conversation.Count > 0)
                sections.Add(string.Join("\n\n", conversation.Select(x => $"[{x.Role}]: {x.Text}")));
        }
        else
        {
            if (lastUserIdx > 0)
            {
                var history = string.Join("\n\n", conversation.Take(lastUserIdx).Select(x => $"[{x.Role}]: {x.Text}"));
                sections.Add($"Previous conversation:\n{history}\n\nContinue the conversation based on the above context.");
            }
            sections.Add(conversation[lastUserIdx].Text);
            if (lastUserIdx + 1 < conversation.Count)
                sections.Add(string.Join("\n\n", conversation.Skip(lastUserIdx + 1).Select(x => $"[{x.Role}]: {x.Text}")));
        }

        if (fileAttachments.Count > 0)
        {
            sections.Add($"Attached files are saved in the current working directory ({string.Join(", ", fileAttachments)}). Inspect them before answering.");
        }

        return (string.Join("\n\n", sections), imagePaths);
    }

    public static string? ResolveEffort(JsonObject chat, string? defaultEffort = null)
    {
        var effort = chat.GetString("reasoning_effort")
            ?? chat.GetObject("reasoning")?.GetString("reasoning_effort")
            ?? defaultEffort;
        return !string.IsNullOrEmpty(effort) && EffortLevels.Contains(effort) ? effort.ToLowerInvariant() : null;
    }

    static string ExtractItemText(JsonObject item)
    {
        if (item.GetString("text") is { } text)
            return text;
        if (item["content"] is JsonArray content)
        {
            var sb = new StringBuilder();
            foreach (var block in content)
            {
                if (block is JsonValue bv && bv.TryGetValue<string>(out var s))
                    sb.Append(s);
                else if (block is JsonObject bo && bo.GetString("text") is { } t)
                    sb.Append(t);
            }
            return sb.ToString();
        }
        return "";
    }

    public override async Task<JsonObject> ChatAsync(JsonObject chat, ChatContext context)
    {
        var executable = FindExecutable();
        if (executable == null)
            return await base.ChatAsync(chat, context).ConfigAwait();

        if (chat.GetArray("modalities")?.Any(m => m?.GetValue<string>() != "text") == true)
            throw new InvalidOperationException("Codex CLI (codex) supports text responses only.");

        var requestedModel = chat.GetString("model") ?? "";
        var model = ProviderModel(requestedModel) ?? requestedModel;
        chat["model"] = model;
        chat = await ProcessChatAsync(chat, Id).ConfigAwait();

        var effort = ResolveEffort(chat, ReasoningEffort);

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        var startedAt = DateTimeOffset.UtcNow;
        var writer = context.NoStore ? new StreamCheckpointWriter(null, null) : CreateStreamWriter(context);
        var threadId = "";
        var agentMessages = new Dictionary<string, string>();
        var reasoningParts = new Dictionary<string, string>();
        var anonCounter = 0;
        JsonObject? usage = null;
        var turnCompleted = false;
        string? turnFailedError = null;
        string? lastError = null;
        var rawLines = new List<string>();
        var content = "";
        var reasoning = "";

        var workdir = Path.Combine(Path.GetTempPath(), "llms-codex-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workdir);
        startInfo.WorkingDirectory = workdir;

        try
        {
            var (prompt, imagePaths) = BuildPrompt(chat.GetArray("messages"), workdir);

            var args = startInfo.ArgumentList;
            foreach (var arg in new[] { "exec", "--json", "--ephemeral", "--skip-git-repo-check", "--sandbox", "read-only", "--color", "never" })
                args.Add(arg);
            if (!string.IsNullOrEmpty(model))
            {
                args.Add("--model");
                args.Add(model);
            }
            if (!string.IsNullOrEmpty(effort))
            {
                args.Add("-c");
                args.Add($"model_reasoning_effort=\"{effort}\"");
            }
            if (chat.GetObject("response_format") is { } rf && rf.GetString("type") == "json_schema"
                && rf.GetObject("json_schema")?.GetObject("schema") is { } schema)
            {
                var schemaPath = Path.Combine(workdir, "output_schema.json");
                await File.WriteAllTextAsync(schemaPath, schema.ToJsonString(ChatJson.Options)).ConfigAwait();
                args.Add("--output-schema");
                args.Add(schemaPath);
            }
            foreach (var imgPath in imagePaths)
            {
                args.Add("--image");
                args.Add(imgPath);
            }
            args.Add("-");

            Log.LogInformation("Running: codex exec --json --ephemeral --model {Model}{Effort}", model,
                effort != null ? $" -c model_reasoning_effort=\"{effort}\"" : "");

            using var process = new Process { StartInfo = startInfo };
            process.Start();
            try
            {
                await process.StandardInput.WriteAsync(prompt).ConfigAwait();
                await process.StandardInput.FlushAsync().ConfigAwait();
                process.StandardInput.Close();

                var stderrTask = process.StandardError.ReadToEndAsync(context.CancellationToken);
                string? line;
                while ((line = await process.StandardOutput.ReadLineAsync(context.CancellationToken).ConfigAwait()) != null)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    var trimmed = line.Trim();
                    if (trimmed.Length == 0)
                        continue;
                    rawLines.Add(trimmed);
                    var obj = ChatJson.TryParseObject(trimmed);
                    if (obj == null)
                        continue;

                    switch (obj.GetString("type"))
                    {
                        case "thread.started":
                            threadId = obj.GetString("thread_id") ?? threadId;
                            break;
                        case "item.updated":
                        case "item.completed":
                        {
                            if (obj.GetObject("item") is not { } item)
                                break;
                            var itemType = item.GetString("type");
                            if (itemType is not ("agent_message" or "reasoning"))
                                break;
                            var text = ExtractItemText(item);
                            if (text.Length == 0)
                                break;
                            var itemId = item.GetString("id") ?? $"_anon_{++anonCounter}";
                            if (itemType == "agent_message")
                            {
                                agentMessages[itemId] = text;
                                content = string.Join("\n\n", agentMessages.Values);
                            }
                            else
                            {
                                reasoningParts[itemId] = text;
                                reasoning = string.Join("\n\n", reasoningParts.Values);
                            }
                            var msg = new JsonObject
                            {
                                ["role"] = "assistant",
                                ["content"] = content,
                                ["model"] = model,
                                ["timestamp"] = startedAt.ToUnixTimeMilliseconds(),
                            };
                            if (reasoning.Length > 0)
                                msg["reasoning"] = reasoning;
                            await writer.WriteAsync(msg).ConfigAwait();
                            break;
                        }
                        case "turn.completed":
                            turnCompleted = true;
                            usage = obj.GetObject("usage")?.Clone() ?? usage;
                            break;
                        case "turn.failed":
                            turnFailedError = (obj["error"] is JsonObject eo ? eo.GetString("message") : obj.GetString("error"))
                                ?? obj.GetString("message") ?? "codex turn failed";
                            break;
                        case "error":
                            lastError = obj.GetString("message") ?? obj.GetObject("error")?.GetString("message") ?? lastError;
                            break;
                    }
                }

                await process.WaitForExitAsync(context.CancellationToken).ConfigAwait();
                var stderr = (await stderrTask.ConfigAwait()).Trim();

                if (turnFailedError != null)
                    throw new InvalidOperationException($"codex CLI error: {turnFailedError}");
                if (process.ExitCode != 0)
                {
                    var err = lastError
                        ?? (stderr.Length > 0 ? stderr : null)
                        ?? (rawLines.Count > 0 ? string.Join("\n", rawLines.TakeLast(5)) : null)
                        ?? $"codex exited with code {process.ExitCode}";
                    throw new InvalidOperationException($"codex CLI error: {err}");
                }
                if (!turnCompleted && content.Length == 0)
                {
                    throw new InvalidOperationException(lastError != null
                        ? $"codex CLI error: {lastError}"
                        : "No result found in codex CLI json output");
                }

                var finalMsg = new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = content,
                    ["model"] = model,
                    ["timestamp"] = startedAt.ToUnixTimeMilliseconds(),
                };
                if (reasoning.Length > 0)
                    finalMsg["reasoning"] = reasoning;
                await writer.WriteAsync(finalMsg, final: true).ConfigAwait();

                var cliResult = new JsonObject
                {
                    ["thread_id"] = threadId,
                    ["status"] = turnCompleted ? "completed" : "ok",
                    ["response"] = content,
                    ["usage"] = usage ?? new JsonObject(),
                };
                if (reasoning.Length > 0)
                    cliResult["reasoning"] = reasoning;

                return ToCliResponse(cliResult, chat, startedAt, content, reasoning, context);
            }
            catch
            {
                CliExecutable.TryTerminate(process);
                await writer.FlushAsync().ConfigAwait();
                throw;
            }
        }
        finally
        {
            try { Directory.Delete(workdir, recursive: true); } catch { }
        }
    }

    public static JsonObject ToCliResponse(JsonObject cliResponse, JsonObject chat, DateTimeOffset startedAt,
        string content = "", string reasoning = "", ChatContext? context = null)
    {
        if (context != null)
            context.ProviderResponse = cliResponse;

        var resultText = (cliResponse.GetString("response") ?? content).TrimEnd('\n');

        var usage = cliResponse.GetObject("usage");
        var inputTokens = usage?.GetLong("input_tokens") ?? 0;
        var outputTokens = usage?.GetLong("output_tokens") ?? 0;
        var totalTokens = usage?.GetLong("total_tokens") ?? (inputTokens + outputTokens);
        var usageOut = new JsonObject
        {
            ["prompt_tokens"] = inputTokens,
            ["completion_tokens"] = outputTokens,
            ["total_tokens"] = totalTokens,
        };
        if ((usage?.GetLong("cached_input_tokens") ?? usage?.GetLong("cache_read_tokens")) is > 0 and var cached)
            usageOut["prompt_tokens_details"] = new JsonObject { ["cached_tokens"] = cached };
        if (usage?.GetLong("reasoning_tokens") is > 0 and var reasoningTokens)
            usageOut["completion_tokens_details"] = new JsonObject { ["reasoning_tokens"] = reasoningTokens };

        var message = new JsonObject
        {
            ["role"] = "assistant",
            ["content"] = resultText,
        };
        if (!string.IsNullOrEmpty(reasoning))
            message["reasoning"] = reasoning;

        return new JsonObject
        {
            ["id"] = cliResponse.GetString("thread_id") ?? "",
            ["object"] = "chat.completion",
            ["created"] = startedAt.ToUnixTimeSeconds(),
            ["model"] = chat.GetString("model") ?? "",
            ["choices"] = new JsonArray(new JsonObject
            {
                ["index"] = 0,
                ["message"] = message,
                ["finish_reason"] = "stop",
            }),
            ["usage"] = usageOut,
            ["metadata"] = new JsonObject
            {
                ["duration"] = (long)(DateTimeOffset.UtcNow - startedAt).TotalMilliseconds,
                ["pricing"] = "0/0",
            },
        };
    }
}
