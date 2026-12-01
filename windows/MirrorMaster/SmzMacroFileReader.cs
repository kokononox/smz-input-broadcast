using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace Smz.MirrorMaster;

internal static class SmzMacroFileReader
{
    private static readonly Regex PayloadPattern = new(
        @"SMZDATA\s+1(?:\s+[+-]?\d+){12}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    internal static bool TryRead(string path, long capturedAtTicks, out SmzScreenSample? sample)
    {
        sample = null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            string contents = reader.ReadToEnd();
            SmzScreenSample? newestValid = null;
            foreach (Match match in PayloadPattern.Matches(contents))
            {
                if (SmzScreenSample.TryParse(match.Value, capturedAtTicks, out SmzScreenSample? candidate) && candidate is not null)
                    newestValid = candidate;
            }
            sample = newestValid;
            return sample is not null;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return false;
    }
}
