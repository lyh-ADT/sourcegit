using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace SourceGit.Models
{
    public partial class PartialChangeBuilder
    {
        [GeneratedRegex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@")]
        private static partial Regex REG_INDICATOR();

        public static byte[] Build(byte[] oldContent, TextDiff diff, ISet<int> excludedAdditions, ISet<int> excludedDeletions)
        {
            var oldLines = SplitLines(oldContent);
            using var output = new MemoryStream();
            var oldIndex = 0;
            var i = 0;

            while (i < diff.Lines.Count)
            {
                var line = diff.Lines[i];
                if (line.Type != TextDiffLineType.Indicator)
                {
                    i++;
                    continue;
                }

                var match = REG_INDICATOR().Match(line.Content);
                if (!match.Success)
                {
                    i++;
                    continue;
                }

                var oldStart = int.Parse(match.Groups[1].Value);
                var oldCount = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 1;
                var copyUntil = oldCount == 0 ? oldStart : oldStart - 1;
                if (copyUntil > oldLines.Count)
                    copyUntil = oldLines.Count;

                while (oldIndex < copyUntil)
                    WriteLine(output, oldLines[oldIndex++]);

                i++;
                while (i < diff.Lines.Count && diff.Lines[i].Type != TextDiffLineType.Indicator)
                {
                    var body = diff.Lines[i];
                    switch (body.Type)
                    {
                        case TextDiffLineType.Normal:
                            if (oldIndex < oldLines.Count)
                                WriteLine(output, oldLines[oldIndex]);
                            oldIndex++;
                            break;
                        case TextDiffLineType.Deleted:
                            {
                                var oldLine = oldIndex < oldLines.Count ? oldLines[oldIndex] : Array.Empty<byte>();
                                // An excluded deletion means the old line is kept. Otherwise
                                // the deletion is part of the partial commit.
                                if (excludedDeletions.Contains(body.OldLineNumber))
                                    WriteLine(output, oldLine);
                                oldIndex++;
                            }
                            break;
                        case TextDiffLineType.Added:
                            if (!excludedAdditions.Contains(body.NewLineNumber))
                            {
                                output.Write(body.RawContent, 0, body.RawContent.Length);
                                if (!body.NoNewLineEndOfFile)
                                    output.WriteByte((byte)'\n');
                            }
                            break;
                    }

                    i++;
                }
            }

            while (oldIndex < oldLines.Count)
                WriteLine(output, oldLines[oldIndex++]);

            return output.ToArray();
        }

        private static List<byte[]> SplitLines(byte[] content)
        {
            var lines = new List<byte[]>();
            var start = 0;
            for (var i = 0; i < content.Length; i++)
            {
                if (content[i] != (byte)'\n')
                    continue;

                var line = new byte[i - start + 1];
                Buffer.BlockCopy(content, start, line, 0, line.Length);
                lines.Add(line);
                start = i + 1;
            }

            if (start < content.Length)
            {
                var line = new byte[content.Length - start];
                Buffer.BlockCopy(content, start, line, 0, line.Length);
                lines.Add(line);
            }

            return lines;
        }

        private static void WriteLine(Stream output, byte[] line)
        {
            output.Write(line, 0, line.Length);
        }
    }
}
