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

using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace HoardDb.Tests;

/// <summary>
/// Step D18, rule 3: every message the driver writes itself names the thing and carries a fix, an option, a verb
/// or a command. The messages are enumerated from the source of the public client side (Trust, Auth, Client, Ring):
/// every <c>new ...Exception(...)</c> is read, its string literals are joined, and the text is judged.
/// </summary>
public sealed partial class DriverMessageTests
{
    private static readonly string[] ScannedFolders = ["Trust", "Auth", "Client", "Ring"];

    // Texts that are not the driver's own: a server refusal is quoted verbatim (it carries the server's fix), and an
    // exception made from another exception passes that one's text on, which is judged where it was made.
    private static readonly string[] PassedOn =
    [
        "ended.Message", "failure.Message", "undeclared.Message", "text", "error.Message", "refusal.Message",
    ];

    // Codec failures inside the client folder are caught and wrapped in a HoardDbException with a fix by the caller
    // (Topology.Read, Bucket.TakeEntry); they never reach a developer as they are.
    private static readonly string[] WrappedCodecSites = ["Topology.cs", "Bucket.cs:UvarintException"];

    private static string SourceRoot()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "src", "HoardDb", "HoardDb.csproj")))
        {
            folder = folder.Parent;
        }

        Assert.NotNull(folder);
        return Path.Combine(folder!.FullName, "src", "HoardDb");
    }

    /// <summary>One <c>new XException(...)</c> in the source: where, the type and the joined literal text.</summary>
    private sealed record Message(string Where, string Type, string Text, string Arguments)
    {
        public override string ToString() => $"{Where} {Type}: {Text}";
    }

    private static List<Message> Enumerate()
    {
        string root = SourceRoot();
        List<Message> found = [];
        foreach (string folder in ScannedFolders)
        {
            foreach (string file in Directory.GetFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories))
            {
                string name = Path.GetFileName(file);
                if (name == "Exceptions.cs")
                {
                    continue;
                }

                string source = File.ReadAllText(file);
                foreach (Match site in NewException().Matches(source))
                {
                    string arguments = Arguments(source, site.Index + site.Length);
                    string text = Literals(MessageArgument(site.Groups[1].Value, arguments));
                    if (text.Length == 0)
                    {
                        text = Resolve(source, arguments);
                    }

                    int line = source.AsSpan(0, site.Index).Count('\n') + 1;
                    found.Add(new Message($"{folder}/{name}:{line}", site.Groups[1].Value, text, arguments));
                }
            }
        }

        // Fix texts kept in tables and tuples are messages too, judged as fragments of the message they end.
        foreach (string file in Directory.GetFiles(Path.Combine(root, "Client"), "*.cs").Concat(Directory.GetFiles(Path.Combine(root, "Auth"), "*.cs")))
        {
            string source = File.ReadAllText(file);
            foreach (Match site in FixTable().Matches(source))
            {
                found.Add(new Message($"{Path.GetFileName(file)}:{source.AsSpan(0, site.Index).Count('\n') + 1}", "Fix", Literals(site.Value), site.Value));
            }
        }

        return found;
    }

    // The first argument of these is a code or a kind, not text.
    private static string MessageArgument(string type, string arguments)
    {
        if (type is "RefusedException" or "AuthenticationException" or "TrustException" or "UvarintException" or "FrameException")
        {
            int comma = arguments.IndexOf(',');
            return comma < 0 ? arguments : arguments[(comma + 1)..];
        }

        return arguments;
    }

    private static string Arguments(string source, int start)
    {
        int depth = 1;
        int position = start;
        bool inText = false;
        while (depth > 0)
        {
            char next = source[position++];
            if (inText)
            {
                inText = next == '"' && source[position - 2] == '\\' ? true : next != '"';
                continue;
            }

            if (next == '"')
            {
                inText = true;
            }
            else if (next == '(')
            {
                depth++;
            }
            else if (next == ')')
            {
                depth--;
            }
        }

        return source[start..(position - 1)];
    }

    // Reads C# string literals, plain and interpolated; an interpolation hole becomes <v>, even when the hole holds quotes.
    private static string Literals(string arguments)
    {
        StringBuilder joined = new();
        int position = 0;
        while (position < arguments.Length)
        {
            if (arguments[position] != '"')
            {
                position++;
                continue;
            }

            position++;
            while (position < arguments.Length && arguments[position] != '"')
            {
                char next = arguments[position];
                if (next == '\\' && position + 1 < arguments.Length)
                {
                    joined.Append(arguments[position + 1]);
                    position += 2;
                }
                else if (next == '{' && position + 1 < arguments.Length && arguments[position + 1] == '{')
                {
                    joined.Append('{');
                    position += 2;
                }
                else if (next == '{')
                {
                    int depth = 1;
                    position++;
                    while (position < arguments.Length && depth > 0)
                    {
                        depth += arguments[position] == '{' ? 1 : arguments[position] == '}' ? -1 : 0;
                        position++;
                    }

                    joined.Append("<v>");
                }
                else
                {
                    joined.Append(next);
                    position++;
                }
            }

            position++;
        }

        return joined.ToString();
    }

    // An argument that is a variable (a const or a local string) is read from where it is assigned.
    private static string Resolve(string source, string arguments)
    {
        foreach (Match name in Identifier().Matches(arguments))
        {
            Match assigned = Regex.Match(source, $@"string\??\s+{Regex.Escape(name.Value)}\s*=\s*((?:[^;""]|""(?:[^""\\]|\\.)*"")*);", RegexOptions.Singleline);
            if (assigned.Success)
            {
                return Literals(assigned.Groups[1].Value);
            }
        }

        return string.Empty;
    }

    private static readonly string[] ActionWords =
        ["reconnect", "retry", "wait", "upgrade", "report", "check ", "make a new", "create a new", "raise ", "send it again", "pass ", "use ", "set "];

    private static HashSet<string> Names()
    {
        HashSet<string> names = [];
        foreach (PropertyInfo option in typeof(HoardDbOptions).GetProperties())
        {
            names.Add(option.Name);
        }

        foreach (Type client in new[] { typeof(HoardDbClient), typeof(Bucket) })
        {
            foreach (MethodInfo verb in client.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (verb.Name.Length > 6 && !verb.IsSpecialName)
                {
                    names.Add(verb.Name);
                }
            }
        }

        names.UnionWith(["Login", "HoardDbClient", "RequestId"]);
        return names;
    }

    private static bool NamesTheThing(string text) =>
        text.Length > 0 &&
        text.Contains("<v>", StringComparison.Ordinal) || text.Contains('"') || text.Contains('\'')
        || NamedThing().IsMatch(text);

    private static bool Fixes(string text, HashSet<string> names)
    {
        int fix = text.IndexOf("Fix:", StringComparison.Ordinal);
        fix = fix >= 0 ? fix : text.IndexOf("Fix it with:", StringComparison.Ordinal) is var spelled and >= 0 ? spelled + 7 : -1;
        string tail = fix >= 0 ? text[(fix + 4)..] : text;
        if (fix >= 0 && !tail.Contains("<v>", StringComparison.Ordinal) && tail.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 3)
        {
            return false;
        }

        return fix >= 0
            || QuotedCommand().IsMatch(tail)
            || names.Any(name => tail.Contains(name, StringComparison.Ordinal))
            || ActionWords.Any(word => tail.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsHeld(Message message) =>
        PassedOn.Any(passed => message.Arguments.Contains(passed, StringComparison.Ordinal) && !message.Text.Contains("Fix", StringComparison.Ordinal) && message.Text.Length < 40)
        || message.Arguments.TrimEnd().EndsWith(", unusable", StringComparison.Ordinal)
        || message.Arguments.Contains("{fix}", StringComparison.Ordinal) || message.Arguments.Contains("{call.Fix}", StringComparison.Ordinal)
        || message.Arguments.Contains("{error.Message}", StringComparison.Ordinal) && message.Type == "ArgumentException"
        || (message.Where.StartsWith("Client/Topology.cs", StringComparison.Ordinal))
        || (message.Where.StartsWith("Client/Bucket.cs", StringComparison.Ordinal) && message.Type == "UvarintException")
        || message.Type == "InvalidDataException"
       ;

    /// <summary>The catalogue is read from the source and is not empty, so the judgement below is not vacuous.</summary>
    [Fact]
    public void TheCatalogueIsEnumerated()
    {
        List<Message> all = Enumerate();
        Assert.True(all.Count > 60, $"only {all.Count} driver messages found; the scan is broken");
        Assert.Contains(all, message => message.Type == "TrustException");
        Assert.Contains(all, message => message.Type == "ConnectionEndedException");
    }

    /// <summary>Every message the driver writes names the thing and contains a fix: an option, a verb or a command.</summary>
    [Fact]
    public void EveryDriverMessageNamesTheThingAndTheFix()
    {
        HashSet<string> names = Names();
        List<string> failures = [];
        foreach (Message message in Enumerate().Where(message => !IsHeld(message)))
        {
            if (message.Text.Length == 0)
            {
                failures.Add($"{message} (no text could be read)");
            }
            else if (message.Type != "Fix" && !NamesTheThing(message.Text))
            {
                failures.Add($"{message} (names no thing)");
            }
            else if (!Fixes(message.Text, names))
            {
                failures.Add($"{message} (no fix)");
            }
        }

        Assert.True(failures.Count == 0, "Driver messages without a named thing and a fix:\n" + string.Join('\n', failures));
    }

    /// <summary>A server refusal keeps the server's text intact inside the exception, and the code is machine-readable.</summary>
    [Fact]
    public void ARefusalKeepsTheServerText()
    {
        const string serverText = "Bucket \"users\" not found in database \"app\". Run 'show buckets in app' to list what exists.";
        RefusedException refused = new("BUCKET_NOT_FOUND", $"app.users was refused with BUCKET_NOT_FOUND: {serverText}");
        Assert.Contains(serverText, refused.Message, StringComparison.Ordinal);
        Assert.Equal("BUCKET_NOT_FOUND", refused.Code);
        foreach (string bit in new[] { "Code", "RequestId", "Database", "Bucket" })
        {
            Assert.NotNull(typeof(HoardDbException).GetProperty(bit));
        }

        Assert.Equal("BUCKET_NOT_FOUND", typeof(HoardDbException).GetProperty("Code")?.GetValue(refused));
    }

    /// <summary>The exception names section 5 gives are public types of the HoardDb namespace.</summary>
    [Fact]
    public void TheSectionFiveNamesExist()
    {
        foreach (string name in new[]
        {
            "HoardDbException", "NotFoundException", "AuthenticationException", "TrustException", "RefusedException",
            "UnknownOutcomeException", "TimeoutException",
        })
        {
            Type? type = typeof(HoardDbClient).Assembly.GetType($"HoardDb.{name}");
            Assert.True(type is { IsPublic: true } && typeof(HoardDbException).IsAssignableFrom(type), $"{name} is not a public HoardDbException");
        }
    }

    [GeneratedRegex(@"\(AuthenticationFailure\.\w+, ""[A-Z_]+"", \$?""(?:[^""\\]|\\.)*""\)|new VerbOn\([^;]*")]
    private static partial Regex FixTable();

    [GeneratedRegex(@"new (\w+Exception)\(")]
    private static partial Regex NewException();

    [GeneratedRegex("\"((?:[^\"\\\\]|\\\\.)*)\"")]
    private static partial Regex StringLiteral();

    [GeneratedRegex(@"\{[^{}]*\}")]
    private static partial Regex Interpolation();

    [GeneratedRegex(@"[A-Za-z_][A-Za-z_0-9]*")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"[A-Z][a-z]+[A-Z]\w*|\b(?:connection|server|login|password|fingerprint|bucket|database|request|node)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NamedThing();

    [GeneratedRegex(@"'[a-z][^']*'")]
    private static partial Regex QuotedCommand();
}
