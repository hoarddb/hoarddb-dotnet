// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 Boeger IT Sh.p.k
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System.Globalization;
using System.Text.Json;

namespace HoardDb.Conformance;

/// <summary>
/// Finds and loads the shared vector corpus: <c>clients/testdata/</c> in the monorepo,
/// <c>testdata/</c> at the root of the exported repository. Nothing is copied into this tree.
/// </summary>
/// <remarks>
/// The search order is the environment variable <c>HOARDDB_TESTDATA</c>, then the two paths the
/// spec names relative to the test's base directory, then <c>testdata/</c> in each directory
/// above the test's base directory. The last step is what finds the monorepo's
/// <c>clients/testdata/</c>: the base directory is inside <c>clients/dotnet/test/...</c>, and
/// <c>clients/</c> is one of the directories above it.
/// </remarks>
public static class Testdata
{
    /// <summary>The environment variable that names the corpus directory.</summary>
    public const string EnvironmentVariable = "HOARDDB_TESTDATA";

    private const string DriverVectorsDirectory = "driver-vectors";

    // The BSON depth-limit rows nest as deep as the codec's own limit allows, so the reader's
    // default of 64 would refuse a file the codec must read. 512 is far above the corpus (301).
    private const int FileMaxDepth = 512;

    private static readonly Lazy<string> RootDirectory = new(FindRoot);

    /// <summary>The directory that holds the vector files, such as <c>bson-vectors/</c> and <c>driver-vectors/</c>.</summary>
    public static string Root => RootDirectory.Value;

    /// <summary>The absolute path of the vector file <paramref name="relativePath"/>, for example
    /// <c>driver-vectors/ring-inputs.json</c>.</summary>
    /// <exception cref="FileNotFoundException">The file is not under <see cref="Root"/>; the message names both the full path and the root.</exception>
    public static string Path(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("A vector file name is needed, such as \"driver-vectors/v1.json\".", nameof(relativePath));
        }

        string fullPath = System.IO.Path.Combine(Root, relativePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException(
                $"Vector file \"{relativePath}\" was not found at \"{fullPath}\". Fix: check the name against the files under \"{Root}\".",
                fullPath);
        }

        return fullPath;
    }

    /// <summary>Loads the vector file <paramref name="relativePath"/> as JSON. The caller owns the document.</summary>
    public static JsonDocument Load(string relativePath) =>
        JsonDocument.Parse(File.ReadAllBytes(Path(relativePath)), new JsonDocumentOptions { MaxDepth = FileMaxDepth });

    /// <summary>
    /// The exact source text of the JSON number <paramref name="number"/>. A 19-digit bucket id read
    /// as a <see cref="double"/> would lose its low digits; its text cannot.
    /// </summary>
    /// <exception cref="InvalidOperationException">The element is not an integer; the message names what it found and the fix.</exception>
    public static string IntegerText(JsonElement number)
    {
        if (number.ValueKind != JsonValueKind.Number)
        {
            throw new InvalidOperationException(
                $"Expected a JSON number, found {number.ValueKind}. Fix: pass the number itself, not its string or object wrapper.");
        }

        string text = number.GetRawText();
        for (int index = 0; index < text.Length; index++)
        {
            bool isSign = text[index] == '-' && index == 0;
            if (!char.IsAsciiDigit(text[index]) && !isSign)
            {
                throw new InvalidOperationException(
                    $"\"{text}\" is not an integer. Fix: read a whole number here, with no fraction or exponent, or use a decimal for a fractional value.");
            }
        }

        return text;
    }

    /// <summary>The integer <paramref name="number"/> as a <see cref="long"/>, from its exact text.</summary>
    public static long Long(JsonElement number) =>
        long.Parse(IntegerText(number), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

    /// <summary>The integer <paramref name="number"/> as a <see cref="ulong"/>, from its exact text.</summary>
    public static ulong Ulong(JsonElement number) =>
        ulong.Parse(IntegerText(number), NumberStyles.None, CultureInfo.InvariantCulture);

    /// <summary>The integer <paramref name="number"/> as a <see cref="decimal"/>, from its exact text.</summary>
    public static decimal Decimal(JsonElement number) =>
        decimal.Parse(IntegerText(number), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

    private static string FindRoot()
    {
        string? fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            if (IsTestdataRoot(fromEnvironment))
            {
                return System.IO.Path.GetFullPath(fromEnvironment);
            }

            throw new DirectoryNotFoundException(
                $"{EnvironmentVariable} is set to \"{fromEnvironment}\", which is not a testdata directory. " +
                $"Fix: point it at the directory that holds {DriverVectorsDirectory}/ and bson-vectors/, or unset it.");
        }

        string baseDirectory = AppContext.BaseDirectory;
        var looked = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string candidate in Candidates(baseDirectory))
        {
            if (!seen.Add(candidate))
            {
                continue;
            }

            looked.Add(candidate);
            if (IsTestdataRoot(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException(
            "No testdata directory was found. Looked in: " + string.Join(", ", looked) + ". " +
            $"Fix: set {EnvironmentVariable} to the directory that holds {DriverVectorsDirectory}/, " +
            "or run the tests from inside the repository that carries testdata/.");
    }

    private static IEnumerable<string> Candidates(string baseDirectory)
    {
        yield return System.IO.Path.GetFullPath(System.IO.Path.Combine(baseDirectory, "..", "..", "testdata"));
        yield return System.IO.Path.GetFullPath(System.IO.Path.Combine(baseDirectory, "..", "..", "..", "testdata"));

        for (DirectoryInfo? directory = new(baseDirectory); directory is not null; directory = directory.Parent)
        {
            yield return System.IO.Path.Combine(directory.FullName, "testdata");
        }
    }

    // A directory named testdata is the corpus only when it carries the driver vectors; a stray
    // testdata/ somewhere above the build output must not be mistaken for it.
    private static bool IsTestdataRoot(string candidate) =>
        Directory.Exists(candidate) && Directory.Exists(System.IO.Path.Combine(candidate, DriverVectorsDirectory));
}
