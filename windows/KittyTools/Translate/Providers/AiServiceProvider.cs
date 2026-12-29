// 大模型翻译（用户自建 AI 实例：OpenAI 兼容 / Azure OpenAI / Anthropic），SSE 流式输出。
// 支持纯 AI 语种自动识别（[[lang:src->dst]] 首行无感剥离并实时回填 UI）与纯 AI 多模态识图翻译（OpenAI/Azure image_url + Anthropic image）。
using System.Text.Json.Nodes;
using KittyTools.Core;
using KittyTools.Infrastructure;

namespace KittyTools;

internal static class AiServiceProvider
{
    public static async IAsyncEnumerable<string> StreamAsync(
        TranslateServiceConfig service,
        TranslateRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var protocol = Protocol(service.Protocol);
        var model = service.Model?.Trim() ?? string.Empty;
        var key = TranslateServiceStore.Instance?.Secret(service) ?? string.Empty;
        var url = AiEndpoint.Resolve(service.BaseUrl, protocol);
        if (url is null || model.Length == 0)
        {
            throw TranslateError.Config(T("请先在设置里填写服务地址和模型"));
        }

        if (string.IsNullOrWhiteSpace(key) && !AiEndpoint.IsLocalNetwork(url))
        {
            throw TranslateError.Config(T("请先在设置里填写 API Key"));
        }

        var extra = ExtraBody.Read(service.ExtraBody).Fields;
        IReadOnlyList<IReadOnlyDictionary<string, object?>> tiers = ExtraBody.OwnsThinking(extra)
            ? new[] { new Dictionary<string, object?>() }
            : AiEndpoint.Tiers(url, protocol, model);

        var isVision = request.ImagePng is { Length: > 0 };
        var extraPrompt = request.InPanel ? ExtraPrompt.Cleaned(service.ExtraPrompt) : null;
        var system = isVision
            ? AiLanguageProtocol.BuildVisionSystemPrompt(
                request.From, request.To, request.AutoTarget, request.FirstLanguage, request.SecondLanguage, extraPrompt)
            : AiLanguageProtocol.BuildTextSystemPrompt(
                request.From, request.To, request.DetectLanguage, request.AutoTarget,
                request.FirstLanguage, request.SecondLanguage, request.IsWord, request.Explains, extraPrompt);

        JsonArray Conversation()
        {
            var conversation = new JsonArray();
            if (isVision)
            {
                var base64 = Convert.ToBase64String(request.ImagePng!);
                var content = new JsonArray();
                if (protocol == AiProtocol.Anthropic)
                {
                    content.Add((JsonNode)new JsonObject
                    {
                        ["type"] = "image",
                        ["source"] = new JsonObject
                        {
                            ["type"] = "base64",
                            ["media_type"] = "image/png",
                            ["data"] = base64,
                        },
                    });
                    content.Add((JsonNode)new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = "Transcribe and translate all text in this image.",
                    });
                }
                else
                {
                    content.Add((JsonNode)new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = "Transcribe and translate all text in this image.",
                    });
                    content.Add((JsonNode)new JsonObject
                    {
                        ["type"] = "image_url",
                        ["image_url"] = new JsonObject
                        {
                            ["url"] = "data:image/png;base64," + base64,
                        },
                    });
                }

                conversation.Add((JsonNode)new JsonObject { ["role"] = "user", ["content"] = content });
                return conversation;
            }

            if (request.Explains)
            {
                var (sentence, entry) = SentenceExplain.Example(request.To);
                conversation.Add((JsonNode)new JsonObject { ["role"] = "user", ["content"] = sentence });
                conversation.Add((JsonNode)new JsonObject { ["role"] = "assistant", ["content"] = entry });
            }

            conversation.Add((JsonNode)new JsonObject { ["role"] = "user", ["content"] = request.Text });
            return conversation;
        }

        IAsyncEnumerable<string> rawStream;
        switch (protocol)
        {
            case AiProtocol.Anthropic:
            {
                var body = new JsonObject
                {
                    ["model"] = model,
                    ["system"] = system,
                    ["max_tokens"] = 4096,
                    ["stream"] = true,
                    ["messages"] = Conversation(),
                };
                var headers = new Dictionary<string, string>
                {
                    ["x-api-key"] = key,
                    ["anthropic-version"] = "2023-06-01",
                };
                rawStream = AiStreamRunner.RunAsync(
                    url, headers, body, tiers, model,
                    AiStreamRunner.AnthropicDelta, cancellationToken, keepsMaxTokens: true, extra);
                break;
            }
            case AiProtocol.Azure:
            case AiProtocol.OpenAi:
            default:
            {
                var body = new JsonObject
                {
                    ["model"] = model,
                    ["stream"] = true,
                    ["messages"] = Conversation(),
                };
                ((JsonArray)body["messages"]!).Insert(0, new JsonObject { ["role"] = "system", ["content"] = system });
                if (AiEndpoint.MaxTokens(url, protocol) is { } maxTokens && !ExtraBody.OwnsOutputLimit(extra, protocol))
                {
                    body["max_tokens"] = maxTokens;
                }

                var headers = new Dictionary<string, string>();
                if (protocol == AiProtocol.Azure)
                {
                    headers["api-key"] = key;
                }
                else if (key.Length > 0)
                {
                    headers["Authorization"] = $"Bearer {key}";
                }

                rawStream = AiStreamRunner.RunAsync(
                    url, headers, body, tiers, model,
                    AiStreamRunner.OpenAiDelta, cancellationToken, extra: extra);
                break;
            }
        }

        if (!isVision && !request.DetectLanguage)
        {
            await foreach (var piece in rawStream.WithCancellation(cancellationToken))
            {
                yield return piece;
            }

            yield break;
        }

        var langNotified = false;
        var sourceNotified = false;
        string? lastYielded = null;
        var latestRaw = string.Empty;
        var truncated = false;

        var enumerator = rawStream.GetAsyncEnumerator(cancellationToken);
        try
        {
            while (true)
            {
                bool moved;
                try
                {
                    moved = await enumerator.MoveNextAsync();
                }
                catch (TranslateError error) when (error == TranslateError.Truncated)
                {
                    truncated = true;
                    break;
                }
                catch (TranslateError error) when (isVision && LooksLikeVisionUnsupported(error))
                {
                    throw TranslateError.Config(T("当前 AI 模型不支持识图，请换支持视觉的模型或在设置中关闭「AI 识图」"));
                }

                if (!moved)
                {
                    break;
                }

                latestRaw = enumerator.Current;
                if (isVision)
                {
                    var parsed = AiLanguageProtocol.ParseVisionStreaming(latestRaw, final: false);
                    if (!langNotified && parsed.Detected is { } detected)
                    {
                        langNotified = true;
                        request.OnLanguageDetected?.Invoke(detected);
                    }

                    if (!sourceNotified && parsed.SourceComplete && !string.IsNullOrWhiteSpace(parsed.SourceText))
                    {
                        sourceNotified = true;
                        request.OnVisionSourceRecognized?.Invoke(parsed.SourceText);
                    }

                    if (parsed.NoText)
                    {
                        throw new TranslateError(T("图片中没有识别到文字"));
                    }

                    var output = parsed.Pending ? string.Empty : parsed.Translation;
                    if (output != lastYielded)
                    {
                        lastYielded = output;
                        yield return output;
                    }
                }
                else
                {
                    var parsed = AiLanguageProtocol.ParseTextStreaming(latestRaw, final: false);
                    if (!langNotified && parsed.Detected is { } detected)
                    {
                        langNotified = true;
                        request.OnLanguageDetected?.Invoke(detected);
                    }

                    var output = parsed.PendingHeader ? string.Empty : parsed.Visible;
                    if (output != lastYielded)
                    {
                        lastYielded = output;
                        yield return output;
                    }
                }
            }
        }
        finally
        {
            await enumerator.DisposeAsync();
        }

        // 流结束再做一次 final 解析，确保短文本或未闭合标签不会丢字
        if (isVision)
        {
            var done = AiLanguageProtocol.ParseVisionStreaming(latestRaw, final: true);
            if (!langNotified && done.Detected is { } detected)
            {
                request.OnLanguageDetected?.Invoke(detected);
            }

            if (!sourceNotified && !string.IsNullOrWhiteSpace(done.SourceText))
            {
                request.OnVisionSourceRecognized?.Invoke(done.SourceText);
            }

            if (done.NoText)
            {
                throw new TranslateError(T("图片中没有识别到文字"));
            }

            if (done.Translation.Length == 0)
            {
                throw TranslateError.EmptyResult;
            }

            if (done.Translation != lastYielded)
            {
                yield return done.Translation;
            }
        }
        else
        {
            var done = AiLanguageProtocol.ParseTextStreaming(latestRaw, final: true);
            if (!langNotified && done.Detected is { } detected)
            {
                request.OnLanguageDetected?.Invoke(detected);
            }

            if (done.Visible.Length == 0)
            {
                throw TranslateError.EmptyResult;
            }

            if (done.Visible != lastYielded)
            {
                yield return done.Visible;
            }
        }

        if (truncated)
        {
            throw TranslateError.Truncated;
        }
    }

    /// <summary>
    /// 纯 AI 识图原位盖图翻译：一次发图给支持视觉的 AI，返回真实国家语种 + 每个文字块的 0..1000 坐标与译文。
    /// </summary>
    public static async Task<AiOverlayResult> OverlayTranslateAsync(
        TranslateServiceConfig service,
        byte[] png,
        int imageWidth,
        int imageHeight,
        Lang? fixedSource,
        Lang target,
        bool autoTarget,
        Lang firstLanguage,
        Lang secondLanguage,
        CancellationToken cancellationToken)
    {
        var protocol = Protocol(service.Protocol);
        var model = service.Model?.Trim() ?? string.Empty;
        var key = TranslateServiceStore.Instance?.Secret(service) ?? string.Empty;
        var url = AiEndpoint.Resolve(service.BaseUrl, protocol);
        if (url is null || model.Length == 0)
        {
            throw TranslateError.Config(T("请先在设置里填写服务地址和模型"));
        }

        if (string.IsNullOrWhiteSpace(key) && !AiEndpoint.IsLocalNetwork(url))
        {
            throw TranslateError.Config(T("请先在设置里填写 API Key"));
        }

        var extra = ExtraBody.Read(service.ExtraBody).Fields;
        IReadOnlyList<IReadOnlyDictionary<string, object?>> tiers = ExtraBody.OwnsThinking(extra)
            ? new[] { new Dictionary<string, object?>() }
            : AiEndpoint.Tiers(url, protocol, model);

        var system = AiOverlayProtocol.BuildOverlaySystemPrompt(
            imageWidth, imageHeight, fixedSource, target, autoTarget, firstLanguage, secondLanguage, extraPrompt: null);
        var base64 = Convert.ToBase64String(png);
        var content = new JsonArray();
        if (protocol == AiProtocol.Anthropic)
        {
            content.Add((JsonNode)new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject
                {
                    ["type"] = "base64",
                    ["media_type"] = "image/png",
                    ["data"] = base64,
                },
            });
            content.Add((JsonNode)new JsonObject
            {
                ["type"] = "text",
                ["text"] = "Locate, transcribe, identify language, and translate every text block in this screenshot as JSON.",
            });
        }
        else
        {
            content.Add((JsonNode)new JsonObject
            {
                ["type"] = "text",
                ["text"] = "Locate, transcribe, identify language, and translate every text block in this screenshot as JSON.",
            });
            content.Add((JsonNode)new JsonObject
            {
                ["type"] = "image_url",
                ["image_url"] = new JsonObject
                {
                    ["url"] = "data:image/png;base64," + base64,
                },
            });
        }

        var conversation = new JsonArray { (JsonNode)new JsonObject { ["role"] = "user", ["content"] = content } };
        IAsyncEnumerable<string> rawStream;
        if (protocol == AiProtocol.Anthropic)
        {
            var body = new JsonObject
            {
                ["model"] = model,
                ["system"] = system,
                ["max_tokens"] = 4096,
                ["stream"] = true,
                ["messages"] = conversation,
            };
            var headers = new Dictionary<string, string>
            {
                ["x-api-key"] = key,
                ["anthropic-version"] = "2023-06-01",
            };
            rawStream = AiStreamRunner.RunAsync(
                url, headers, body, tiers, model,
                AiStreamRunner.AnthropicDelta, cancellationToken, keepsMaxTokens: true, extra);
        }
        else
        {
            var body = new JsonObject
            {
                ["model"] = model,
                ["stream"] = true,
                ["messages"] = conversation,
            };
            ((JsonArray)body["messages"]!).Insert(0, new JsonObject { ["role"] = "system", ["content"] = system });
            if (AiEndpoint.MaxTokens(url, protocol) is { } maxTokens && !ExtraBody.OwnsOutputLimit(extra, protocol))
            {
                body["max_tokens"] = maxTokens;
            }

            var headers = new Dictionary<string, string>();
            if (protocol == AiProtocol.Azure)
            {
                headers["api-key"] = key;
            }
            else if (key.Length > 0)
            {
                headers["Authorization"] = $"Bearer {key}";
            }

            rawStream = AiStreamRunner.RunAsync(
                url, headers, body, tiers, model,
                AiStreamRunner.OpenAiDelta, cancellationToken, extra: extra);
        }

        var latest = string.Empty;
        try
        {
            await foreach (var piece in rawStream.WithCancellation(cancellationToken))
            {
                latest = piece;
            }
        }
        catch (TranslateError error) when (error == TranslateError.Truncated && latest.Length > 0)
        {
            // 部分截断仍尝试解析已完整返回的块
        }
        catch (TranslateError error) when (LooksLikeVisionUnsupported(error))
        {
            throw TranslateError.Config(T("当前 AI 模型不支持识图，请换支持视觉的模型或在设置中关闭「AI 识图」"));
        }

        if (AiOverlayProtocol.ParseOverlayResponse(latest) is { } parsed)
        {
            return parsed;
        }

        throw new TranslateError(T("AI 未能返回有效的图片文字位置，请重试或在浮窗里查看"));
    }

    private static bool LooksLikeVisionUnsupported(TranslateError error)
    {
        if (error.Status is not (400 or 404 or 422))
        {
            return false;
        }

        var msg = (error.ServerMessage ?? error.Message).ToLowerInvariant();
        return msg.Contains("image_url") || msg.Contains("vision") || msg.Contains("multimodal") ||
               msg.Contains("image") || msg.Contains("content must be a string");
    }

    public static AiProtocol Protocol(string? value) => AiEndpoint.ParseProtocol(value);
}
