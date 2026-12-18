// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines;

/// <summary>
/// The JSON Schemas (2020-12) of the documents the pipeline engine reads and writes, as text: the
/// run plan, and the step contract's request and result. Kept here, beside the records they
/// describe, so a change to one is a change to the other in the same place; validated where the
/// schema library is.
/// </summary>
public static class PipelineSchemas
{
    /// <summary><c>silexgis/run-plan@2</c>.</summary>
    public const string RunPlanV2 = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:schema:run-plan:2",
          "title": "SilexGIS run plan, version 2",
          "type": "object",
          "required": ["schema", "run", "steps"],
          "additionalProperties": false,
          "properties": {
            "schema": { "const": "silexgis/run-plan@2" },
            "run": {
              "type": "object",
              "required": ["id", "project", "kind", "ref", "commit", "definitionHash", "definitionSource"],
              "additionalProperties": false,
              "properties": {
                "id": { "type": "string", "format": "uuid" },
                "project": { "type": "string", "format": "uuid" },
                "kind": { "enum": ["therion-project"] },
                "ref": { "type": "string", "minLength": 1, "maxLength": 300 },
                "commit": { "type": "string", "pattern": "^([0-9a-f]{40}|[0-9a-f]{64})(?![\\s\\S])" },
                "commitTime": { "type": ["string", "null"], "format": "date-time" },
                "definitionHash": { "$ref": "#/$defs/sha256" },
                "definitionSource": { "enum": ["project", "repository"] },
                "template": { "type": ["string", "null"], "maxLength": 140 },
                "retryOf": { "type": ["string", "null"], "format": "uuid" },
                "retryFrom": { "anyOf": [{ "type": "null" }, { "$ref": "#/$defs/stepId" }] }
              }
            },
            "warnings": {
              "type": "array", "maxItems": 32,
              "items": {
                "type": "object", "required": ["code", "message"], "additionalProperties": false,
                "properties": { "code": { "type": "string", "maxLength": 100 }, "message": { "type": "string", "maxLength": 1000 } }
              }
            },
            "steps": { "type": "array", "minItems": 1, "maxItems": 64, "items": { "$ref": "#/$defs/step" } }
          },
          "$defs": {
            "sha256": { "type": "string", "pattern": "^[0-9a-f]{64}(?![\\s\\S])" },
            "stepId": { "type": "string", "pattern": "^[a-z0-9]([a-z0-9._-]{0,98}[a-z0-9])?(?![\\s\\S])" },
            "portName": { "type": "string", "pattern": "^[a-z][a-z0-9-]{0,39}(?![\\s\\S])" },
            "step": {
              "type": "object",
              "required": ["id", "type", "dependsOn", "placement", "parameters", "paramsHash", "runner", "inputs", "outputs", "resources", "cancellable"],
              "additionalProperties": false,
              "properties": {
                "id": { "$ref": "#/$defs/stepId" },
                "type": { "type": "string", "pattern": "^[a-z][a-z0-9]*(\\.[a-z][a-z0-9-]*)+@[1-9][0-9]{0,3}(?![\\s\\S])" },
                "dependsOn": { "type": "array", "maxItems": 63, "uniqueItems": true, "items": { "$ref": "#/$defs/stepId" } },
                "placement": { "type": "string", "pattern": "^(api|worker:[a-z][a-z0-9-]{0,39})(?![\\s\\S])" },
                "parameters": { "type": "object" },
                "paramsHash": { "$ref": "#/$defs/sha256" },
                "runner": {
                  "type": "object", "required": ["shape"], "additionalProperties": false,
                  "properties": {
                    "shape": { "enum": ["in-process", "service", "container"] },
                    "capability": { "type": ["string", "null"], "pattern": "^[a-z][a-z0-9-]{0,39}(?![\\s\\S])" },
                    "minVersion": { "type": ["string", "null"], "maxLength": 50 },
                    "image": { "type": ["string", "null"], "pattern": "^[a-z0-9][a-z0-9._/-]*@sha256:[0-9a-f]{64}(?![\\s\\S])" }
                  }
                },
                "inputs": {
                  "type": "array", "maxItems": 16,
                  "items": {
                    "type": "object", "required": ["name", "step", "output"], "additionalProperties": false,
                    "properties": {
                      "name": { "$ref": "#/$defs/portName" }, "step": { "$ref": "#/$defs/stepId" }, "output": { "$ref": "#/$defs/portName" }
                    }
                  }
                },
                "outputs": {
                  "type": "array", "maxItems": 16,
                  "items": {
                    "type": "object", "required": ["name", "kind"], "additionalProperties": false,
                    "properties": {
                      "name": { "$ref": "#/$defs/portName" },
                      "kind": { "type": "string", "pattern": "^[a-z][a-z0-9]*(\\.[a-z][a-z0-9-]*)+(?![\\s\\S])" },
                      "many": { "type": "boolean" }
                    }
                  }
                },
                "resources": {
                  "type": "object", "required": ["class", "timeoutSeconds"], "additionalProperties": false,
                  "properties": {
                    "class": { "enum": ["small", "medium", "large", "gpu"] },
                    "timeoutSeconds": { "type": "integer", "minimum": 1, "maximum": 86400 }
                  }
                },
                "sandbox": {
                  "anyOf": [
                    { "type": "null" },
                    {
                      "type": "object", "required": ["network", "inputs"], "additionalProperties": false,
                      "properties": {
                        "network": { "enum": ["none", "egress"] },
                        "inputs": { "enum": ["read-only"] },
                        "isolation": { "enum": [null, "confined", "per-job"] }
                      }
                    }
                  ]
                },
                "cancellable": { "type": "boolean" },
                "target": { "type": ["string", "null"], "minLength": 1, "maxLength": 40, "pattern": "^[a-z](?:-?[a-z0-9])*(?![\\s\\S])" }
              }
            }
          }
        }
        """;

    /// <summary><c>silexgis/step-request@1</c>: the record <see cref="StepRequest"/>, member for member.</summary>
    public const string StepRequestV1 = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:schema:step-request:1",
          "title": "SilexGIS step request, version 1",
          "type": "object",
          "required": ["schema", "attemptId", "runId", "stepId", "type", "attempt", "parameters", "inputs", "outputs", "timeoutSeconds", "limits"],
          "additionalProperties": false,
          "properties": {
            "schema": { "const": "silexgis/step-request@1" },
            "attemptId": { "type": "string", "format": "uuid" },
            "runId": { "type": "string", "format": "uuid" },
            "stepId": { "type": "string", "pattern": "^[a-z0-9]([a-z0-9._-]{0,98}[a-z0-9])?(?![\\s\\S])" },
            "type": { "type": "string", "pattern": "^[a-z][a-z0-9]*(\\.[a-z][a-z0-9-]*)+@[1-9][0-9]{0,3}(?![\\s\\S])" },
            "attempt": { "type": "integer", "minimum": 1 },
            "parameters": { "type": "object" },
            "inputs": {
              "type": "array", "maxItems": 32000,
              "items": {
                "type": "object", "required": ["port", "kind", "path", "sha256", "sizeBytes"], "additionalProperties": false,
                "properties": {
                  "port": { "$ref": "#/$defs/portName" },
                  "kind": { "$ref": "#/$defs/kind" },
                  "path": { "type": "string", "minLength": 1, "maxLength": 260 },
                  "sha256": { "type": "string", "pattern": "^[0-9a-f]{64}(?![\\s\\S])" },
                  "sizeBytes": { "type": "integer", "minimum": 0 }
                }
              }
            },
            "outputs": {
              "type": "array", "maxItems": 16,
              "items": {
                "type": "object", "required": ["name", "kind"], "additionalProperties": false,
                "properties": {
                  "name": { "$ref": "#/$defs/portName" },
                  "kind": { "$ref": "#/$defs/kind" },
                  "many": { "type": "boolean" }
                }
              }
            },
            "timeoutSeconds": { "type": "integer", "minimum": 1, "maximum": 86400 },
            "sandbox": {
              "anyOf": [
                { "type": "null" },
                {
                  "type": "object", "required": ["network", "inputs"], "additionalProperties": false,
                  "properties": {
                    "network": { "enum": ["none", "egress"] },
                    "inputs": { "enum": ["read-only"] },
                    "isolation": { "enum": [null, "confined", "per-job"] }
                  }
                }
              ]
            },
            "limits": {
              "type": "object", "required": ["maxOutputBytes", "maxOutputFileBytes", "maxOutputFiles"], "additionalProperties": false,
              "properties": {
                "maxOutputBytes": { "type": "integer", "minimum": 0 },
                "maxOutputFileBytes": { "type": "integer", "minimum": 0 },
                "maxOutputFiles": { "type": "integer", "minimum": 0, "maximum": 2000 }
              }
            },
            "sourceDateEpoch": { "type": ["integer", "null"] }
          },
          "$defs": {
            "portName": { "type": "string", "pattern": "^[a-z][a-z0-9-]{0,39}(?![\\s\\S])" },
            "kind": { "type": "string", "pattern": "^[a-z][a-z0-9]*(\\.[a-z][a-z0-9-]*)+(?![\\s\\S])" }
          }
        }
        """;

    /// <summary><c>silexgis/step-result@1</c>: what a step's <c>result.json</c> must be.</summary>
    public const string StepResultV1 = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:schema:step-result:1",
          "type": "object",
          "required": ["schema", "attemptId", "status", "outputs"],
          "additionalProperties": false,
          "properties": {
            "schema": { "const": "silexgis/step-result@1" },
            "attemptId": { "type": "string", "format": "uuid" },
            "status": { "enum": ["ok", "failed", "refused", "cancelled"] },
            "errorCode": { "type": ["string", "null"], "maxLength": 100 },
            "message": { "type": ["string", "null"], "maxLength": 4000 },
            "outputs": {
              "type": "array", "maxItems": 2000,
              "items": {
                "type": "object", "required": ["port", "path", "sha256", "sizeBytes"], "additionalProperties": false,
                "properties": {
                  "port": { "type": "string", "pattern": "^[a-z][a-z0-9-]{0,39}(?![\\s\\S])" },
                  "path": { "type": "string", "minLength": 1, "maxLength": 260 },
                  "sha256": { "type": "string", "pattern": "^[0-9a-f]{64}(?![\\s\\S])" },
                  "sizeBytes": { "type": "integer", "minimum": 0 },
                  "outputId": {
                    "anyOf": [
                      { "type": "null" },
                      { "type": "string", "minLength": 1, "maxLength": 40, "pattern": "^[a-z](?:-?[a-z0-9])*(?![\\s\\S])" },
                      { "enum": ["lox", "3d", "plan-pdf", "extended-pdf", "plan-svg", "extended-svg", "kml", "dxf", "sql", "csv",
                                 "survey-list-html", "continuation-list-html", "shp"] }
                    ]
                  }
                }
              }
            },
            "tool": {
              "anyOf": [
                { "type": "null" },
                {
                  "type": "object", "required": ["name", "version"], "additionalProperties": false,
                  "properties": { "name": { "type": "string", "maxLength": 100 }, "version": { "type": "string", "maxLength": 100 } }
                }
              ]
            },
            "data": { "type": ["object", "null"] }
          }
        }
        """;

    /// <summary>
    /// <c>therion-1.json</c>: the pipeline file, version 1, for a Therion project. Strict — an unknown
    /// key anywhere is an error with a position — and the only description of the file; the
    /// documentation's reference is made from its descriptions. It grows by addition within
    /// version 1; anything that changes the meaning of an existing key is version 2. No place in it
    /// admits both text and another scalar type, which is what lets a plain scalar the file meant
    /// as text be read back as text.
    /// </summary>
    public const string TherionProjectV1 = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:pipeline:therion-project:1",
          "title": "SilexGIS pipeline file for a Therion project, version 1",
          "type": "object",
          "required": ["version", "kind"],
          "additionalProperties": false,
          "properties": {
            "version": { "const": 1, "description": "The version of this file's format." },
            "kind": { "const": "therion-project" },
            "extends": {
              "type": "string",
              "pattern": "^[a-z][a-z0-9-]{0,39}/[a-z][a-z0-9-]{0,39}@[1-9][0-9]{0,3}(?![\\s\\S])",
              "description": "A template kept in SilexGIS, as owner/name@version. Left out, with no targets: silexgis/default@1."
            },
            "inputs": {
              "type": "object",
              "maxProperties": 32,
              "propertyNames": { "pattern": "^[a-z][a-zA-Z0-9-]{0,39}(?![\\s\\S])" },
              "description": "Values for the template's inputs. Which are allowed is the template's to say."
            },
            "targets": {
              "type": "array", "minItems": 1, "maxItems": 1,
              "items": { "$ref": "#/$defs/target" },
              "description": "What to build. One target in this version of SilexGIS. Given here, it replaces the template's."
            }
          },
          "$defs": {
            "id": { "type": "string", "minLength": 1, "maxLength": 40, "pattern": "^[a-z](?:-?[a-z0-9])*(?![\\s\\S])" },
            "path": { "type": "string", "minLength": 1, "maxLength": 260 },
            "target": {
              "type": "object",
              "required": ["id", "thconfig"],
              "additionalProperties": false,
              "properties": {
                "id": { "$ref": "#/$defs/id", "description": "A stable name for the target." },
                "thconfig": { "$ref": "#/$defs/path", "description": "The Therion configuration file, relative to the repository's root." },
                "scale": { "type": "integer", "minimum": 50, "maximum": 100000, "description": "Map scale, 1 : n. Left out: the installation's default." },
                "outputs": {
                  "type": "array", "minItems": 1, "maxItems": 32,
                  "items": { "$ref": "#/$defs/output" },
                  "description": "What Therion is asked to export. Left out: the installation's default outputs."
                }
              }
            },
            "output": {
              "oneOf": [
                {
                  "enum": ["lox", "3d", "plan-pdf", "extended-pdf", "plan-svg", "extended-svg", "kml", "dxf", "sql", "csv",
                           "survey-list-html", "continuation-list-html", "shp"],
                  "description": "An export by its short name; the name is also the output's id."
                },
                {
                  "type": "object",
                  "required": ["id", "export"],
                  "additionalProperties": false,
                  "properties": {
                    "id": { "$ref": "#/$defs/id", "description": "A stable name for the output. Renaming it makes a new output." },
                    "export": {
                      "type": "object",
                      "required": ["type", "format"],
                      "additionalProperties": false,
                      "properties": {
                        "type": { "enum": ["model", "map", "database", "survey-list", "continuation-list"] },
                        "format": { "enum": ["loch", "survex", "kml", "dxf", "esri", "pdf", "svg", "sql", "csv", "html"] },
                        "projection": { "enum": ["plan", "extended"] }
                      }
                    }
                  }
                }
              ]
            }
          }
        }
        """;

    /// <summary>Every schema here, by the name it is published under.</summary>
    public static IReadOnlyDictionary<string, string> All { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["run-plan-2.json"] = RunPlanV2,
        ["step-request-1.json"] = StepRequestV1,
        ["step-result-1.json"] = StepResultV1,
        ["therion-1.json"] = TherionProjectV1,
    };
}
