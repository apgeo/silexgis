// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SilexGis.Domain.Pipelines.Workers;

/// <summary>
/// The JSON Schemas (2020-12) of the build workers' messages, as text, beside the records they
/// describe. The one home of each message's bounds: the routes check what they were sent against
/// these and state no rule of their own.
/// </summary>
/// <remarks>
/// Envelopes are open — a member a side does not know is ignored — and what they carry of the step
/// contract is not: a task's request is held to the contract's own schema, which a claim's answer
/// embeds whole. A result is only held to being an object here: the engine judges it, as it judges
/// every step's. A number of bytes is bounded by what every JSON reader keeps exactly.
/// </remarks>
public static class WorkerSchemas
{
    private const string Definitions = """
        "protocol": { "type": "integer", "minimum": 1, "maximum": 2147483647 },
            "capability": { "type": "string", "pattern": "^[a-z][a-z0-9-]{0,39}(?![\\s\\S])" },
            "stepType": { "type": "string", "maxLength": 100, "pattern": "^[a-z][a-z0-9]*(\\.[a-z][a-z0-9-]*)+@[1-9][0-9]{0,3}(?![\\s\\S])" },
            "sha256": { "type": "string", "pattern": "^[0-9a-f]{64}(?![\\s\\S])" },
            "bytes": { "type": "integer", "minimum": 0, "maximum": 9007199254740991 },
            "seconds": { "type": "integer", "minimum": 0, "maximum": 604800 }
        """;

    private const string AnnouncementMembers = """
        "protocol": { "$ref": "#/$defs/protocol" },
            "software": { "type": "string", "minLength": 1, "maxLength": 100 },
            "capabilities": { "type": "array", "maxItems": 16, "uniqueItems": true, "items": { "$ref": "#/$defs/capability" } },
            "steps": {
              "type": "array", "maxItems": 64,
              "items": {
                "type": "object", "required": ["type", "timeoutSeconds"],
                "properties": {
                  "type": { "$ref": "#/$defs/stepType" },
                  "toolVersion": { "type": ["string", "null"], "maxLength": 200 },
                  "toolEnvironment": { "type": ["string", "null"], "maxLength": 100 },
                  "timeoutSeconds": { "type": "integer", "minimum": 1, "maximum": 604800 }
                }
              }
            },
            "runner": {
              "type": "object",
              "required": ["cancelStep", "liveLogs", "networkIsolation", "resourceLimits", "confined", "perJobIsolation",
                           "resourceMetrics", "inputProtection", "maxInputBytes", "maxOutputBytes"],
              "properties": {
                "cancelStep": { "type": "boolean" },
                "liveLogs": { "type": "boolean" },
                "networkIsolation": { "type": "boolean" },
                "resourceLimits": { "type": "boolean" },
                "confined": { "type": "boolean" },
                "perJobIsolation": { "type": "boolean" },
                "resourceMetrics": { "type": "boolean" },
                "inputProtection": { "type": "string", "minLength": 1, "maxLength": 20 },
                "maxInputBytes": { "$ref": "#/$defs/bytes" },
                "maxOutputBytes": { "$ref": "#/$defs/bytes" }
              }
            },
            "freeDiskBytes": { "anyOf": [{ "type": "null" }, { "$ref": "#/$defs/bytes" }] },
            "once": { "type": "boolean" }
        """;

    /// <summary>A check-in: <see cref="WorkerAnnouncement"/>.</summary>
    public const string Hello = $$"""
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:schema:worker:hello:1",
          "title": "A build worker's check-in",
          "type": "object",
          "required": ["protocol", "software", "capabilities", "steps", "runner"],
          "properties": {
            {{AnnouncementMembers}}
          },
          "$defs": {
            {{Definitions}}
          }
        }
        """;

    /// <summary><see cref="WorkerHelloAnswer"/>.</summary>
    public const string HelloAnswer = $$"""
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:schema:worker:hello-answer:1",
          "title": "What a check-in is answered",
          "type": "object",
          "required": ["protocol", "protocolMin", "protocolMax", "server", "worker", "offers", "leaseSeconds", "heartbeatSeconds", "claimHoldSeconds"],
          "properties": {
            "protocol": { "$ref": "#/$defs/protocol" },
            "protocolMin": { "$ref": "#/$defs/protocol" },
            "protocolMax": { "$ref": "#/$defs/protocol" },
            "server": { "type": "string", "minLength": 1, "maxLength": 100 },
            "worker": {
              "type": "object", "required": ["name", "capabilities", "maxConcurrent", "onDemand"],
              "properties": {
                "name": { "type": "string", "minLength": 1, "maxLength": 100 },
                "capabilities": { "type": "array", "maxItems": 16, "uniqueItems": true, "items": { "$ref": "#/$defs/capability" } },
                "maxConcurrent": { "type": "integer", "minimum": 1, "maximum": 8 },
                "onDemand": { "type": "boolean" }
              }
            },
            "offers": {
              "type": "array", "maxItems": 16,
              "items": {
                "type": "object", "required": ["capability", "offered"],
                "properties": {
                  "capability": { "$ref": "#/$defs/capability" },
                  "offered": { "type": "boolean" },
                  "reason": {
                    "enum": [null, "disabled", "capability_not_allowed", "step_type_not_announced", "sandbox_not_attested",
                             "sandbox_unmet", "operator_missing"]
                  }
                }
              }
            },
            "leaseSeconds": { "$ref": "#/$defs/seconds" },
            "heartbeatSeconds": { "$ref": "#/$defs/seconds" },
            "claimHoldSeconds": { "$ref": "#/$defs/seconds" }
          },
          "$defs": {
            {{Definitions}}
          }
        }
        """;

    /// <summary><see cref="WorkerClaim"/>.</summary>
    public const string Claim = $$"""
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:schema:worker:claim:1",
          "title": "A build worker asking for a task",
          "type": "object",
          "required": ["protocol", "software", "capabilities", "steps", "runner", "waitSeconds"],
          "properties": {
            {{AnnouncementMembers}},
            "waitSeconds": { "type": "integer", "minimum": 0, "maximum": 60 }
          },
          "$defs": {
            {{Definitions}}
          }
        }
        """;

    /// <summary><see cref="WorkerClaimAnswer"/>, with the step contract's request schema in it.</summary>
    public const string ClaimAnswer = $$"""
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:schema:worker:claim-answer:1",
          "title": "A task given to a build worker",
          "type": "object",
          "required": ["protocol", "task"],
          "properties": {
            "protocol": { "$ref": "#/$defs/protocol" },
            "task": {
              "type": "object",
              "required": ["id", "lease", "leaseSeconds", "heartbeatSeconds", "capability", "stepType", "request", "inputs"],
              "properties": {
                "id": { "type": "string", "format": "uuid" },
                "lease": { "type": "string", "pattern": "^[A-Za-z0-9_-]{43}(?![\\s\\S])" },
                "leaseSeconds": { "$ref": "#/$defs/seconds" },
                "heartbeatSeconds": { "$ref": "#/$defs/seconds" },
                "capability": { "$ref": "#/$defs/capability" },
                "stepType": { "$ref": "#/$defs/stepType" },
                "request": { "$ref": "urn:silexgis:schema:step-request:1" },
                "inputs": {
                  "type": "array", "maxItems": 32000,
                  "items": {
                    "type": "object", "required": ["port", "path", "sha256", "bytes"],
                    "properties": {
                      "port": { "type": "string", "pattern": "^[a-z][a-z0-9-]{0,39}(?![\\s\\S])" },
                      "path": { "type": "string", "pattern": "^in/", "maxLength": 310 },
                      "sha256": { "$ref": "#/$defs/sha256" },
                      "bytes": { "$ref": "#/$defs/bytes" }
                    }
                  }
                }
              }
            }
          },
          "$defs": {
            {{Definitions}},
            "stepRequest": {{PipelineSchemas.StepRequestV1}}
          }
        }
        """;

    /// <summary><see cref="WorkerHeartbeat"/>.</summary>
    public const string Heartbeat = $$"""
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:schema:worker:heartbeat:1",
          "title": "A build worker's sign of life for a task it holds",
          "type": "object",
          "required": ["protocol", "phase"],
          "properties": {
            "protocol": { "$ref": "#/$defs/protocol" },
            "phase": { "enum": ["fetching", "running", "uploading"] },
            "progress": {
              "type": ["object", "null"],
              "properties": {
                "fraction": { "type": ["number", "null"], "minimum": 0, "maximum": 1 },
                "code": { "type": ["string", "null"], "maxLength": 60 }
              }
            },
            "log": {
              "type": ["object", "null"], "required": ["offset", "parts"],
              "properties": {
                "offset": { "$ref": "#/$defs/bytes" },
                "parts": {
                  "type": "array", "minItems": 1, "maxItems": 1000,
                  "items": {
                    "type": "object", "required": ["stream", "text"],
                    "properties": {
                      "stream": { "enum": ["engine", "tool"] },
                      "text": { "type": "string", "maxLength": 65536 }
                    }
                  }
                }
              }
            }
          },
          "$defs": {
            {{Definitions}}
          }
        }
        """;

    /// <summary><see cref="WorkerHeartbeatAnswer"/>.</summary>
    public const string HeartbeatAnswer = $$"""
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:schema:worker:heartbeat-answer:1",
          "title": "What a sign of life is answered",
          "type": "object",
          "required": ["protocol", "action"],
          "properties": {
            "protocol": { "$ref": "#/$defs/protocol" },
            "action": { "enum": ["continue", "cancel"] },
            "reason": { "type": ["string", "null"], "maxLength": 100 },
            "leaseSeconds": { "anyOf": [{ "type": "null" }, { "$ref": "#/$defs/seconds" }] },
            "logBytes": { "anyOf": [{ "type": "null" }, { "$ref": "#/$defs/bytes" }] }
          },
          "$defs": {
            {{Definitions}}
          }
        }
        """;

    /// <summary><see cref="WorkerOutputAnswer"/>.</summary>
    public const string OutputAnswer = $$"""
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:schema:worker:output-answer:1",
          "title": "An uploaded output that is in place",
          "type": "object",
          "required": ["protocol", "path", "sha256", "bytes"],
          "properties": {
            "protocol": { "$ref": "#/$defs/protocol" },
            "path": { "type": "string", "minLength": 1, "maxLength": 260 },
            "sha256": { "$ref": "#/$defs/sha256" },
            "bytes": { "$ref": "#/$defs/bytes" }
          },
          "$defs": {
            {{Definitions}}
          }
        }
        """;

    /// <summary><see cref="WorkerComplete"/>.</summary>
    public const string Complete = $$"""
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:schema:worker:complete:1",
          "title": "A step that ended on a build worker",
          "type": "object",
          "required": ["protocol", "exitCode", "timedOut", "wallSeconds"],
          "properties": {
            "protocol": { "$ref": "#/$defs/protocol" },
            "exitCode": { "type": "integer", "minimum": -2147483648, "maximum": 2147483647 },
            "timedOut": { "type": "boolean" },
            "wallSeconds": { "type": "number", "minimum": 0, "maximum": 604800 },
            "result": { "type": ["object", "null"] },
            "resources": { "type": ["object", "null"] }
          },
          "$defs": {
            {{Definitions}}
          }
        }
        """;

    /// <summary><see cref="WorkerFail"/>.</summary>
    public const string Fail = $$"""
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:schema:worker:fail:1",
          "title": "A step a build worker could not run",
          "type": "object",
          "required": ["protocol", "reason"],
          "properties": {
            "protocol": { "$ref": "#/$defs/protocol" },
            "reason": { "enum": ["transient", "refused", "unsettled", "crashed"] },
            "code": { "type": ["string", "null"], "maxLength": 100 },
            "message": { "type": ["string", "null"], "maxLength": 2000 }
          },
          "$defs": {
            {{Definitions}}
          }
        }
        """;

    /// <summary><see cref="WorkerAcknowledgement"/>.</summary>
    public const string Acknowledgement = $$"""
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:schema:worker:acknowledgement:1",
          "title": "A message that was taken",
          "type": "object",
          "required": ["protocol"],
          "properties": {
            "protocol": { "$ref": "#/$defs/protocol" }
          },
          "$defs": {
            {{Definitions}}
          }
        }
        """;

    /// <summary><see cref="WorkerWaitingAnswer"/>.</summary>
    public const string WaitingAnswer = $$"""
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:schema:worker:waiting-answer:1",
          "title": "How many steps wait that a build worker could claim",
          "type": "object",
          "required": ["protocol", "waiting"],
          "properties": {
            "protocol": { "$ref": "#/$defs/protocol" },
            "waiting": {
              "type": "array", "maxItems": 16,
              "items": {
                "type": "object", "required": ["capability", "count"],
                "properties": {
                  "capability": { "$ref": "#/$defs/capability" },
                  "count": { "type": "integer", "minimum": 0, "maximum": 2147483647 }
                }
              }
            }
          },
          "$defs": {
            {{Definitions}}
          }
        }
        """;

    /// <summary>Every schema by the name a recorded conversation and the schemas file call it.</summary>
    public static IReadOnlyDictionary<string, string> All { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["hello"] = Hello,
        ["hello-answer"] = HelloAnswer,
        ["claim"] = Claim,
        ["claim-answer"] = ClaimAnswer,
        ["heartbeat"] = Heartbeat,
        ["heartbeat-answer"] = HeartbeatAnswer,
        ["output-answer"] = OutputAnswer,
        ["complete"] = Complete,
        ["fail"] = Fail,
        ["acknowledgement"] = Acknowledgement,
        ["waiting-answer"] = WaitingAnswer,
    };

    private static readonly JsonSerializerOptions FileFormat = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Every schema in one document, for a program that speaks the protocol and is not this one:
    /// <c>{ "protocol": 1, "schemas": { "hello": { … }, … } }</c>, indented, ending in a line feed.
    /// </summary>
    public static string FileText()
    {
        var schemas = new JsonObject();
        foreach (var (name, text) in All)
        {
            schemas[name] = JsonNode.Parse(text);
        }

        var file = new JsonObject { ["protocol"] = WorkerProtocol.Version, ["schemas"] = schemas };
        return file.ToJsonString(FileFormat) + "\n";
    }
}
