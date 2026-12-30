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
                "retryFrom": { "anyOf": [{ "type": "null" }, { "$ref": "#/$defs/stepId" }] },
                "trialScale": { "type": ["integer", "null"], "minimum": 50, "maximum": 100000 },
                "joinTrial": { "type": ["boolean", "null"] }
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
                  "type": "array", "maxItems": 64,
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
                  "properties": {
                    "name": { "type": "string", "maxLength": 100 },
                    "version": { "type": "string", "maxLength": 100 },
                    "environment": { "type": ["string", "null"], "maxLength": 100 }
                  }
                }
              ]
            },
            "data": { "type": ["object", "null"] }
          }
        }
        """;

    /// <summary>
    /// <c>silexgis/step-resources@1</c>: what one attempt of a step used and how it ended — the
    /// <c>resources</c> of a step and of its attempt, and the file a step without a launcher may write.
    /// </summary>
    public const string StepResourcesV1 = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:schema:step-resources:1",
          "type": "object",
          "required": ["schema", "source"],
          "additionalProperties": false,
          "properties": {
            "schema": { "const": "silexgis/step-resources@1" },
            "source": { "enum": ["wait4", "runner", "step"] },
            "wallMs": { "type": ["integer", "null"], "minimum": 0 },
            "userMs": { "type": ["integer", "null"], "minimum": 0 },
            "sysMs": { "type": ["integer", "null"], "minimum": 0 },
            "maxRssKiB": { "type": ["integer", "null"], "minimum": 0 },
            "minorFaults": { "type": ["integer", "null"], "minimum": 0 },
            "majorFaults": { "type": ["integer", "null"], "minimum": 0 },
            "blockInKiB": { "type": ["integer", "null"], "minimum": 0 },
            "blockOutKiB": { "type": ["integer", "null"], "minimum": 0 },
            "exitCode": { "type": ["integer", "null"] },
            "signal": { "type": ["integer", "null"], "minimum": 1, "maximum": 64 },
            "killedBy": { "enum": ["timeout", "cancelled", "cpu", "file-size", "oom", "disk", "processes", null] },
            "limits": {
              "type": ["object", "null"], "additionalProperties": false,
              "properties": {
                "addressSpaceBytes": { "type": ["integer", "null"], "minimum": 0 },
                "cpuSeconds": { "type": ["integer", "null"], "minimum": 0 },
                "fileSizeBytes": { "type": ["integer", "null"], "minimum": 0 },
                "timeoutSeconds": { "type": ["integer", "null"], "minimum": 0 }
              }
            },
            "confinement": {
              "type": ["object", "null"], "required": ["mechanism"], "additionalProperties": false,
              "properties": {
                "mechanism": { "enum": ["landlock", "bwrap", "none"] },
                "abi": { "type": ["integer", "null"], "minimum": 0, "maximum": 99 },
                "scopes": { "type": "array", "maxItems": 4, "items": { "enum": ["signal", "abstract-unix-socket", "tcp"] } }
              }
            },
            "outputBytes": { "type": ["integer", "null"], "minimum": 0 },
            "leftoverProcesses": { "type": ["integer", "null"], "minimum": 0 },
            "leftoversRemaining": { "type": ["integer", "null"], "minimum": 0 },
            "container": {
              "type": ["object", "null"], "additionalProperties": false,
              "properties": { "oomKillsDelta": { "type": ["integer", "null"], "minimum": 0 } }
            },
            "started": { "type": ["boolean", "null"] }
          }
        }
        """;

    /// <summary>
    /// <c>silexgis/step-progress@1</c>: how far a step running out of process has got. A stage is a
    /// code and never text: the words are the reader's language's, not the step's.
    /// </summary>
    public const string StepProgressV1 = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:schema:step-progress:1",
          "type": "object",
          "required": ["schema", "attemptId", "at"],
          "additionalProperties": false,
          "properties": {
            "schema": { "const": "silexgis/step-progress@1" },
            "attemptId": { "type": "string", "format": "uuid" },
            "fraction": { "type": ["number", "null"], "minimum": 0, "maximum": 1 },
            "code": { "type": ["string", "null"], "pattern": "^[a-z][a-z0-9]*(\\.[a-z][a-z0-9-]*)+(?![\\s\\S])", "maxLength": 60 },
            "at": { "type": "string", "format": "date-time" }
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
              "type": "array", "minItems": 1, "maxItems": 16,
              "items": { "$ref": "#/$defs/target" },
              "description": "What to build: each target one Therion configuration. A server may build fewer than sixteen from one repository. Given here, it replaces the template's."
            },
            "after-build": {
              "$ref": "#/$defs/afterSteps",
              "description": "Outside addresses told after every build of the repository's own branch, succeeded, failed or stopped. Given here, it replaces the template's."
            },
            "after-publish": {
              "$ref": "#/$defs/afterSteps",
              "description": "Outside addresses told after every publication of a release. Given here, it replaces the template's."
            },
            "checks": {
              "type": "array", "maxItems": 16,
              "items": { "$ref": "#/$defs/check" },
              "description": "What each build is checked for. A failed check keeps the build from being published by itself. Given here, it replaces the template's."
            },
            "steps": {
              "type": "array", "maxItems": 8,
              "items": { "$ref": "#/$defs/step" },
              "description": "Steps added after the compiles. Each makes one file, kept with the release under the step's id to be downloaded. A step that fails fails the build. Given here, it replaces the template's."
            },
            "stages": {
              "type": "array", "maxItems": 8,
              "items": { "$ref": "#/$defs/stage" },
              "description": "Named places a person can move a release to between its build and what the cave shows. Given here, it replaces the template's."
            },
            "scans": {
              "type": "array", "maxItems": 8,
              "items": { "$ref": "#/$defs/scan" },
              "description": "Laser scans of the cave each release's survey is measured against. Only shown: a difference never stops a build or a publication, and naming a scan here gives nobody a right to see it."
            }
          },
          "$defs": {
            "id": { "type": "string", "minLength": 1, "maxLength": 40, "pattern": "^[a-z](?:-?[a-z0-9])*(?![\\s\\S])" },
            "afterSteps": {
              "type": "array", "maxItems": 8,
              "items": {
                "type": "object",
                "required": ["uses", "with"],
                "additionalProperties": false,
                "properties": {
                  "uses": { "const": "webhook" },
                  "with": {
                    "type": "object",
                    "required": ["endpoint"],
                    "additionalProperties": false,
                    "properties": {
                      "endpoint": {
                        "$ref": "#/$defs/id",
                        "description": "The id of an outside address defined in SilexGIS by an administrator. The address and its secret are never in this file."
                      }
                    }
                  }
                }
              }
            },
            "names": {
              "type": "array", "maxItems": 32,
              "items": { "type": "string", "minLength": 1, "maxLength": 40, "pattern": "^[a-z0-9](?:-?[a-z0-9])*(?![\\s\\S])" }
            },
            "step": {
              "oneOf": [
                {
                  "type": "object",
                  "required": ["id", "uses"],
                  "additionalProperties": false,
                  "properties": {
                    "id": { "$ref": "#/$defs/id", "description": "A stable name for the step and for the file it makes." },
                    "uses": { "const": "files.bundle", "description": "One ZIP of the target's outputs and of the files of earlier steps." },
                    "target": { "$ref": "#/$defs/id", "description": "The target it belongs to. May be left out when there is one." },
                    "needs": { "$ref": "#/$defs/names", "description": "The steps it runs after." },
                    "with": {
                      "type": "object",
                      "additionalProperties": false,
                      "properties": {
                        "outputs": { "$ref": "#/$defs/names", "description": "The ids of the target's outputs to put in it. Left out: every one." },
                        "steps": { "$ref": "#/$defs/names", "description": "The steps whose files to put in it. It runs after them." }
                      }
                    }
                  }
                },
                {
                  "type": "object",
                  "required": ["id", "uses"],
                  "additionalProperties": false,
                  "properties": {
                    "id": { "$ref": "#/$defs/id", "description": "A stable name for the step and for the file it makes." },
                    "uses": { "const": "survey.loops", "description": "A CSV of the survey's closed loops and their errors, from the compiler's log." },
                    "target": { "$ref": "#/$defs/id", "description": "The target it belongs to. May be left out when there is one." },
                    "needs": { "$ref": "#/$defs/names", "description": "The steps it runs after." }
                  }
                },
                {
                  "type": "object",
                  "required": ["id", "uses", "with"],
                  "additionalProperties": false,
                  "properties": {
                    "id": { "$ref": "#/$defs/id", "description": "A stable name for the step and for the file it makes." },
                    "uses": { "const": "run.shell", "description": "Commands in an image the server's operator chose, with no network. Off unless the operator offers an image and an administrator allows this repository. Everything written to $SILEXGIS_OUT is kept as one ZIP." },
                    "target": { "$ref": "#/$defs/id", "description": "The target it belongs to. May be left out when there is one." },
                    "needs": { "$ref": "#/$defs/names", "description": "The steps it runs after." },
                    "with": {
                      "type": "object",
                      "required": ["image", "script"],
                      "additionalProperties": false,
                      "properties": {
                        "image": { "$ref": "#/$defs/id", "description": "The name the server's operator gave the image." },
                        "script": { "type": "string", "minLength": 1, "maxLength": 8000, "description": "The commands, for /bin/sh, which stops at the first that fails. They read $SILEXGIS_IN and write $SILEXGIS_OUT." },
                        "seconds": { "type": "integer", "minimum": 1, "maximum": 3600, "description": "How long they may take. The server may allow less." },
                        "outputs": { "$ref": "#/$defs/names", "description": "The ids of the target's outputs they are given. Left out: every one." },
                        "steps": { "$ref": "#/$defs/names", "description": "The steps whose files they are given. It runs after them." }
                      }
                    }
                  }
                }
              ]
            },
            "stage": {
              "type": "object",
              "required": ["id"],
              "additionalProperties": false,
              "properties": {
                "id": { "$ref": "#/$defs/id", "description": "A stable name for the stage. 'live' stands for publishing itself and takes only needs and checks." },
                "title": { "type": "string", "minLength": 1, "maxLength": 80, "description": "What people call it. Left out: its id." },
                "who": { "enum": ["publish", "build"], "description": "Who may move a release here: those who may publish it, or those who may start builds. Left out: publish." },
                "checks": { "enum": ["passed", "any"], "description": "Whether a release a check holds back may come here. Left out: passed; for live, any." },
                "needs": { "$ref": "#/$defs/names", "description": "The stages the release must have been in." }
              }
            },
            "scan": {
              "type": "object",
              "required": ["id", "scan"],
              "additionalProperties": false,
              "properties": {
                "id": { "$ref": "#/$defs/id", "description": "A stable name for the scan, shown on the pages." },
                "scan": {
                  "type": "string",
                  "pattern": "^[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}(?![\\s\\S])",
                  "description": "The scan's id: \"Copy the scan's id\" on its card on the cave's page. A scan of a cave this repository does not feed is not found."
                },
                "target": { "$ref": "#/$defs/id", "description": "The target whose survey is measured. May be left out when there is one." },
                "warn-over": { "type": "number", "minimum": 0.05, "maximum": 5, "description": "In metres, at most 5, the distance within which scanned rock counts: a warning is shown when one station in ten or more is further than this from it. Left out: the figures alone." }
              }
            },
            "check": {
              "oneOf": [
                {
                  "type": "object",
                  "required": ["uses", "with"],
                  "additionalProperties": false,
                  "properties": {
                    "uses": { "const": "quality.therion-log", "description": "What the compiler's own log says of the build." },
                    "target": { "$ref": "#/$defs/id", "description": "The target whose build is checked. Left out: every target." },
                    "with": {
                      "type": "object", "minProperties": 1,
                      "additionalProperties": false,
                      "properties": {
                        "fail-on": { "$ref": "#/$defs/logLimits", "description": "The check fails when there is more than this." },
                        "warn-on": { "$ref": "#/$defs/logLimits", "description": "The check warns when there is more than this." }
                      }
                    }
                  }
                },
                {
                  "type": "object",
                  "required": ["uses", "with"],
                  "additionalProperties": false,
                  "properties": {
                    "uses": { "const": "quality.survey-model", "description": "What the model the build made shows of the survey's legs." },
                    "target": { "$ref": "#/$defs/id", "description": "The target whose build is checked. Left out: every target." },
                    "with": {
                      "type": "object", "minProperties": 1,
                      "additionalProperties": false,
                      "properties": {
                        "fail-on": { "$ref": "#/$defs/modelLimits", "description": "The check fails when there is more than this." },
                        "warn-on": { "$ref": "#/$defs/modelLimits", "description": "The check warns when there is more than this." }
                      }
                    }
                  }
                }
              ]
            },
            "logLimits": {
              "type": "object", "minProperties": 1,
              "additionalProperties": false,
              "properties": {
                "errors": { "type": "integer", "minimum": 0, "maximum": 1000000, "description": "Errors in the log." },
                "warnings": { "type": "integer", "minimum": 0, "maximum": 1000000, "description": "Warnings in the log." },
                "loop-closure": { "type": "number", "minimum": 0, "maximum": 1000, "description": "The error of any one loop, in percent of its length." },
                "separate-parts": { "type": "integer", "minimum": 1, "maximum": 1000000, "description": "Parts of the survey that nothing joins; 1 for a survey that hangs together." }
              }
            },
            "modelLimits": {
              "type": "object", "minProperties": 1,
              "additionalProperties": false,
              "properties": {
                "zero-length": { "type": "integer", "minimum": 0, "maximum": 1000000, "description": "Legs of no length." },
                "longest-leg": { "type": "number", "minimum": 1, "maximum": 100000, "description": "The longest leg, in metres." },
                "no-dimensions": { "type": "integer", "minimum": 0, "maximum": 1000000, "description": "Legs without passage dimensions at either end." }
              }
            },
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
                },
                "everyCommit": {
                  "type": "boolean",
                  "description": "Compile and make a version of every commit, even one that changes nothing this target reads. Left out: only a commit that changes what it reads, unless the installation compiles every commit."
                },
                "ownExports": {
                  "type": "boolean",
                  "description": "Keep the export commands of the Therion configuration itself. Left out: they are switched off and only SilexGIS's are run."
                },
                "caveRecord": {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": {
                    "length": { "enum": ["keep", "update"] },
                    "depth": { "enum": ["keep", "update"] }
                  },
                  "description": "Whether publishing writes the survey's length and depth into the cave's record. Left out: keep."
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
                    },
                    "publish": { "$ref": "#/$defs/publish" }
                  }
                },
                {
                  "type": "object",
                  "required": ["id", "from-thconfig"],
                  "additionalProperties": false,
                  "properties": {
                    "id": { "$ref": "#/$defs/id", "description": "A stable name for the output. Renaming it makes a new output." },
                    "from-thconfig": {
                      "$ref": "#/$defs/path",
                      "description": "A file the configuration's own exports write, relative to the repository's root. Therion writes a relative output path beside the configuration that names it. An export named .shp is a folder of shapefiles and is taken as one zip. Needs ownExports."
                    },
                    "publish": { "$ref": "#/$defs/publish" }
                  }
                }
              ]
            },
            "publish": {
              "type": "object",
              "required": ["to"],
              "additionalProperties": false,
              "properties": {
                "to": { "enum": ["none", "survey-model", "document", "vector-layer", "data"] },
                "title": {
                  "type": "string", "minLength": 1, "maxLength": 200,
                  "description": "The name of what is made. Left out: the repository's name and the output's."
                },
                "current": { "type": "boolean", "description": "survey-model only: ask for the cave's current mark." },
                "overlay": {
                  "type": "object",
                  "required": ["kind"],
                  "additionalProperties": false,
                  "properties": {
                    "kind": { "const": "map-sheet" },
                    "placement": { "enum": ["bbox", "manual"] }
                  },
                  "description": "document only, a plan in PDF: also lay it on the map as a sheet."
                },
                "bind": {
                  "type": "object",
                  "additionalProperties": false,
                  "properties": {
                    "persons": { "enum": ["off", "review"] },
                    "sessions": { "enum": ["off", "review"] },
                    "entrances": { "enum": ["off", "review"] },
                    "leads": { "enum": ["off", "review"] }
                  },
                  "description": "data only: what is read from the survey for people to bind. Left out: all four, review."
                }
              },
              "description": "What publishing the output does. Left out: a model goes to the cave's survey model, a drawing becomes a document, anything else is a download only. A vector-layer is made of a KML or a shapefile."
            }
          }
        }
        """;

    /// <summary>
    /// <c>silexgis/therion-inputs@1</c>: every file a Therion build reads, with its hash. A complete
    /// list has its files and neither a reason nor a snapshot; an incomplete one says why and has the
    /// commit's snapshot.
    /// </summary>
    public const string TherionInputsV1 = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:schema:therion-inputs:1",
          "type": "object",
          "required": ["schema", "reader", "thconfig", "complete", "reason", "snapshot", "buildConfigSha256", "sourceConfigSha256", "files"],
          "additionalProperties": false,
          "properties": {
            "schema": { "const": "silexgis/therion-inputs@1" },
            "reader": { "type": "integer", "minimum": 1 },
            "thconfig": { "type": "string", "minLength": 1, "maxLength": 260 },
            "complete": { "type": "boolean" },
            "reason": { "enum": [null, "text-too-large", "names-not-comparable", "budget", "unreadable", "search-path", "policy"] },
            "snapshot": { "anyOf": [{ "type": "null" }, { "type": "string", "pattern": "^[0-9a-f]{64}(?![\\s\\S])" }] },
            "buildConfigSha256": { "type": "string", "pattern": "^[0-9a-f]{64}(?![\\s\\S])" },
            "sourceConfigSha256": { "type": "string", "pattern": "^[0-9a-f]{64}(?![\\s\\S])" },
            "files": {
              "type": "array", "maxItems": 20000,
              "items": {
                "type": "object", "required": ["path", "sha256", "sizeBytes"], "additionalProperties": false,
                "properties": {
                  "path": { "type": "string", "minLength": 1, "maxLength": 260 },
                  "sha256": { "type": "string", "pattern": "^[0-9a-f]{64}(?![\\s\\S])" },
                  "sizeBytes": { "type": "integer", "minimum": 0 }
                }
              }
            }
          },
          "if": { "properties": { "complete": { "const": true } } },
          "then": { "properties": { "reason": { "type": "null" }, "snapshot": { "type": "null" } } },
          "else": { "properties": { "reason": { "type": "string" }, "snapshot": { "type": "string" } } }
        }
        """;

    /// <summary>Every schema here, by the name it is published under.</summary>
    public static IReadOnlyDictionary<string, string> All { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["run-plan-2.json"] = RunPlanV2,
        ["step-request-1.json"] = StepRequestV1,
        ["step-result-1.json"] = StepResultV1,
        ["step-resources-1.json"] = StepResourcesV1,
        ["step-progress-1.json"] = StepProgressV1,
        ["therion-1.json"] = TherionProjectV1,
        ["therion-inputs-1.json"] = TherionInputsV1,
    };

    /// <summary>
    /// The schemas published for people who write pipeline files and templates, by the name each is
    /// served under: the server serves them to a session, the command-line checker prints them, and
    /// their public copies are made from the checker's output. One list, so the three cannot name
    /// different schemas.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Published { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["therion-1.json"] = TherionProjectV1,
        [PipelineTemplateSchema.Name] = PipelineTemplateSchema.Document,
    };
}
