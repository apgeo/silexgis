// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using SilexGis.PipelineLint;

// UTF-8 without a byte-order mark on every platform, so --print-schema writes the schema exactly as
// the server serves it, and a sentence reads the same on a Windows console as in a Linux job's log.
Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
return LintProgram.Run(args, Console.Out, Console.Error, Directory.GetCurrentDirectory());
