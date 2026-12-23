using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Sdk.Capabilities;

namespace AIO.Core.BuiltIn
{
    /// <summary>
    /// Capability that explains anything about AIO MCP from the built-in knowledge base and
    /// points the model at related topics, capabilities and skills to load before asking the user.
    /// </summary>
    internal sealed class ExplainCapability : ICapability
    {
        public const string CapabilityId = "aio.guide.explain";

        private const string KnowledgeReminder =
            "AIO MCP carries extensive built-in knowledge. Before asking the user, call aio.guide.explain for any " +
            "AIO MCP how-to, search_skills/load_skill for related skills, and inspect get_project_context. " +
            "After each workflow stage, revisit related skills and guide topics that could help the next step. " +
            "If a decision or missing detail truly requires user input, ask the user and present concrete options with trade-offs.";

        public CapabilityDescriptor Describe() => new()
        {
            Id = CapabilityId,
            Name = "Explain AIO MCP",
            Description =
                "Explains how to do anything in AIO MCP. Returns a complete built-in guide for a topic or question " +
                "(CLI, MCP tools, workflow stages, SDK, manifest, capabilities, skills, categories, file handlers, " +
                "enrichers, context providers, tools, resources, events, permissions, configuration, storage, " +
                "project context, execution, lifecycle, plugin creation/scaffolding, testing, installing, publishing, " +
                "troubleshooting) plus related topics, capabilities and skills to load. Call this before asking the " +
                "user for AIO MCP information.",
            Version = "1.0.0",
            Tags =
            [
                "aio-mcp",
                "help",
                "guide",
                "explain",
                "documentation",
                "how-to",
                "knowledge",
                "plugin",
                "sdk",
                "reference",
                "troubleshooting"
            ],
            Categories = ["aio.platform-help", "aio.plugin-development"],
            Inputs = ["topic", "question"],
            Outputs = ["guide"],
            Skills = ["aio-platform-guide", "aio-plugin-authoring"],
            InputSchema = JsonNode.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "topic": {
                      "type": "string",
                      "description": "Topic id or alias. Examples: task-discovery, official-plugins, overview, cli, mcp-tools, workflow-stages, plugin-project, manifest, sdk, capabilities, skills, categories, extensions, events, permissions, configuration, storage, project-context, execution, lifecycle, testing-plugins, installing-plugins, publishing, troubleshooting, reference. Use 'list' to list topics."
                    },
                    "question": {
                      "type": "string",
                      "description": "Free-text AIO MCP how-to question. Searches all guide topics when no exact topic matches."
                    },
                    "list": {
                      "type": "boolean",
                      "description": "When true returns all available topics with summaries."
                    },
                    "limit": {
                      "type": "integer",
                      "description": "Maximum number of alternative topic matches to include (1-25, default 5)."
                    }
                  }
                }
                """),
            OutputSchema = JsonNode.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "matched": { "type": "boolean" },
                    "matchedBy": { "type": "string" },
                    "topic": { "type": "string" },
                    "title": { "type": "string" },
                    "summary": { "type": "string" },
                    "guide": { "type": "string" },
                    "relatedTopics": { "type": "array", "items": { "type": "string" } },
                    "relatedCapabilities": { "type": "array", "items": { "type": "string" } },
                    "relatedSkills": { "type": "array", "items": { "type": "string" } },
                    "reminder": { "type": "string" }
                  }
                }
                """)
        };

        public Task<CapabilityResult> ExecuteAsync(
            CapabilityInvocation invocation,
            CancellationToken cancellationToken)
        {
            var topicArgument = invocation.GetStringArgument("topic");
            var question = invocation.GetStringArgument("question");
            var list = false;
            if (invocation.TryGetArgument("list", out var listValue) &&
                listValue.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                list = listValue.GetBoolean();
            }

            var limit = 5;
            if (invocation.TryGetArgument("limit", out var limitValue) &&
                limitValue.ValueKind == JsonValueKind.Number &&
                limitValue.TryGetInt32(out var parsedLimit))
            {
                limit = Math.Clamp(parsedLimit, 1, 25);
            }

            if (list ||
                string.Equals(topicArgument?.Trim(), "list", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(topicArgument?.Trim(), "topics", StringComparison.OrdinalIgnoreCase) ||
                (string.IsNullOrWhiteSpace(topicArgument) && string.IsNullOrWhiteSpace(question)))
            {
                return Task.FromResult(CapabilityResult.Ok(new JsonObject
                {
                    ["topics"] = BuildTopicList(),
                    ["count"] = BuiltInKnowledge.Topics.Count,
                    ["hint"] = "Call aio.guide.explain with {\"topic\":\"<id>\"} or {\"question\":\"...\"} for full guidance.",
                    ["reminder"] = KnowledgeReminder
                }));
            }

            GuideTopic? topic = null;
            var matchedBy = "topic";
            double score = 100;
            IReadOnlyList<string> reasons = [];
            var alternatives = new JsonArray();

            if (!string.IsNullOrWhiteSpace(topicArgument))
            {
                topic = BuiltInKnowledge.Find(topicArgument);
                if (topic is not null)
                {
                    matchedBy = string.Equals(topic.Id, topicArgument.Trim(), StringComparison.OrdinalIgnoreCase)
                        ? "topic"
                        : "alias";
                }
            }

            var query = string.Join(" ", new[] { topicArgument, question }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
            if (topic is null)
            {
                var hits = BuiltInKnowledge.Search(query, limit);
                if (hits.Count > 0)
                {
                    topic = hits[0].Topic;
                    score = Math.Round(hits[0].Score, 2);
                    reasons = hits[0].Reasons;
                    matchedBy = string.IsNullOrWhiteSpace(topicArgument) ? "question-search" : "search";
                    foreach (var hit in hits.Skip(1))
                    {
                        alternatives.Add(new JsonObject
                        {
                            ["topic"] = hit.Topic.Id,
                            ["title"] = hit.Topic.Title,
                            ["score"] = Math.Round(hit.Score, 2)
                        });
                    }
                }
            }

            if (topic is null)
            {
                // Guarantee a useful answer even for unfamiliar phrasing, while surfacing all topics.
                topic = BuiltInKnowledge.Find("overview")!;
                matchedBy = "fallback";
                score = 0;
                return Task.FromResult(CapabilityResult.Ok(BuildResponse(topic, matchedBy, score, reasons, query, alternatives, matched: false)));
            }

            if (alternatives.Count == 0)
            {
                foreach (var hit in BuiltInKnowledge.Search(query, limit).Where(hit => !string.Equals(hit.Topic.Id, topic.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    alternatives.Add(new JsonObject
                    {
                        ["topic"] = hit.Topic.Id,
                        ["title"] = hit.Topic.Title,
                        ["score"] = Math.Round(hit.Score, 2)
                    });
                }
            }

            return Task.FromResult(CapabilityResult.Ok(BuildResponse(topic, matchedBy, score, reasons, query, alternatives, matched: true)));
        }

        private static JsonObject BuildResponse(
            GuideTopic topic,
            string matchedBy,
            double score,
            IReadOnlyList<string> reasons,
            string query,
            JsonArray alternatives,
            bool matched)
        {
            var response = new JsonObject
            {
                ["matched"] = matched,
                ["matchedBy"] = matchedBy,
                ["question"] = string.IsNullOrWhiteSpace(query) ? null : query,
                ["topic"] = topic.Id,
                ["title"] = topic.Title,
                ["summary"] = topic.Summary,
                ["guide"] = topic.Content,
                ["score"] = score,
                ["reasons"] = ToArray(reasons),
                ["relatedTopics"] = ToArray(topic.RelatedTopics),
                ["relatedCapabilities"] = ToArray(topic.RelatedCapabilities),
                ["relatedSkills"] = ToArray(topic.RelatedSkills),
                ["otherMatchingTopics"] = alternatives,
                ["reminder"] = KnowledgeReminder,
                ["nextSteps"] = new JsonArray
                {
                    "Load related skills with load_skill (for example aio-plugin-authoring, aio-plugin-testing, aio-platform-guide).",
                    "Search for additional skills with search_skills using this topic, detected languages or capabilities.",
                    "Inspect the project with get_project_context and follow the active workflow stage via get_stage/check_in.",
                    "Ask the user with concrete options only when the guide, skills and project context do not resolve the decision."
                }
            };

            return response;
        }

        private static JsonArray BuildTopicList()
        {
            var topics = new JsonArray();
            foreach (var topic in BuiltInKnowledge.Topics)
            {
                topics.Add(new JsonObject
                {
                    ["id"] = topic.Id,
                    ["title"] = topic.Title,
                    ["summary"] = topic.Summary,
                    ["aliases"] = ToArray(topic.Aliases),
                    ["tags"] = ToArray(topic.Tags)
                });
            }

            return topics;
        }

        private static JsonArray ToArray(IEnumerable<string> values)
        {
            var array = new JsonArray();
            foreach (var value in values)
            {
                array.Add(value);
            }

            return array;
        }
    }
}
