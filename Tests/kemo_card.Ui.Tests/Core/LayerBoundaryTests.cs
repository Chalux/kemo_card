using System.Text.RegularExpressions;
using System.Xml.Linq;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Core;

[TestFixture]
public sealed class LayerBoundaryTests
{
    private static readonly Regex FrameForbiddenRef = new(
        @"\bKemoCard\.(Domain|Mod)\b",
        RegexOptions.Compiled);

    private static readonly Regex DomainForbiddenRef = new(
        @"\bKemoCard\.Mod\b|res://Src/mod/",
        RegexOptions.Compiled);

    private static readonly Regex FixedForbiddenRef = new(
        @"\bKemoCard\.(Domain|Mod)\b|res://Src/(mod|domain)/",
        RegexOptions.Compiled);

    private static readonly Regex FrameGameSpecificCode = new(
        @"\b(CombatSpeedScale|IPersistentCondContext|GetItemCount|ItemIds|FlagIds|RunSeed|GameDefinitionRegistry|ContentModPipeline|PresentationSettings|ConditionDomains|SoundCues|UiCombatAudioSynth|IContentModLogger|ModStartupContext|PresentationAnimList)\b|res://Src/(mod|domain)/",
        RegexOptions.Compiled);

    private static readonly Regex FrameGameSpecificAnyLine = new(
        @"\b(FeatureModCatalog|kemo_script_sandbox)\b|res://Src/(mod|domain)/",
        RegexOptions.Compiled);

    [Test]
    public void Frame_layer_must_not_reference_Domain_or_Mod()
    {
        var frameDir = TestRepoPaths.LocateDir(Path.Combine("Src", "frame"));
        var violations = FindViolations(
            frameDir,
            FrameForbiddenRef,
            skipDirs: ["bin", "obj"],
            extensions: [".cs", ".props", ".csproj", ".tscn", ".gdshader"],
            skipComments: true);

        Assert.That(
            violations,
            Is.Empty,
            "Src/frame 禁止引用 KemoCard.Domain 或 KemoCard.Mod：\n" + string.Join("\n", violations));
    }

    [Test]
    public void Domain_layer_must_not_reference_Mod()
    {
        var domainDir = TestRepoPaths.LocateDir(Path.Combine("Src", "domain"));
        // LubanGenerated 为外部工具按 schema 生成的纯数据代码，不引用业务 Mod。
        var violations = FindViolations(
            domainDir,
            DomainForbiddenRef,
            skipDirs: ["bin", "obj", "LubanGenerated"],
            extensions: [".cs", ".tscn", ".gdshader"],
            skipComments: true);

        Assert.That(
            violations,
            Is.Empty,
            "Src/domain 禁止引用 KemoCard.Mod 或 res://Src/mod/：\n" + string.Join("\n", violations));
    }

    [Test]
    public void Fixed_layer_must_not_reference_Domain_or_Mod()
    {
        var fixedDir = TestRepoPaths.LocateDir(Path.Combine("Src", "fixed"));
        var violations = FindViolations(
            fixedDir,
            FixedForbiddenRef,
            skipDirs: ["bin", "obj"],
            extensions: [".cs", ".tscn", ".gdshader"],
            skipComments: true);

        Assert.That(
            violations,
            Is.Empty,
            "Src/fixed 禁止引用 KemoCard.Domain、KemoCard.Mod 或业务资源路径：\n" + string.Join("\n", violations));
    }

    [Test]
    public void Core_Luban_and_Scripting_assemblies_match_strict_dependency_whitelists()
    {
        var core = typeof(Frame.Mvc.EventDispatcher).Assembly;
        Assert.That(core.GetName().Name, Is.EqualTo("Frame.Core"));
        Assert.That(core.GetReferencedAssemblies().Where(a =>
            !a.Name!.StartsWith("System", StringComparison.Ordinal) && a.Name != "netstandard"),
            Is.Empty);

        var luban = typeof(Luban.ByteBuf).Assembly;
        Assert.That(luban.GetName().Name, Is.EqualTo("Frame.Luban"));
        Assert.That(luban.GetReferencedAssemblies().Where(a =>
            !a.Name!.StartsWith("System", StringComparison.Ordinal) && a.Name != "netstandard"),
            Is.Empty);

        var scripting = typeof(Frame.Scripting.ModScriptRuntime).Assembly;
        Assert.That(scripting.GetName().Name, Is.EqualTo("Frame.Scripting"));
        Assert.That(scripting.GetReferencedAssemblies().Where(a =>
            !a.Name!.StartsWith("System", StringComparison.Ordinal)
            && a.Name != "netstandard"
            && a.Name != "Frame.Core"
            && !a.Name!.StartsWith("Puerts", StringComparison.Ordinal)),
            Is.Empty);
    }

    [Test]
    public void Framework_project_files_have_no_forbidden_references_and_partition_every_source_file_exactly_once()
    {
        var frameDir = TestRepoPaths.LocateDir(Path.Combine("Src", "frame"));
        var coreProj = Path.Combine(frameDir, "build", "Core", "Frame.Core.csproj");
        var lubanProj = Path.Combine(frameDir, "build", "Luban", "Frame.Luban.csproj");
        var scriptingProj = Path.Combine(frameDir, "build", "Scripting", "Frame.Scripting.csproj");
        var godotProps = Path.Combine(frameDir, "Frame.Godot.props");

        foreach (var pureNetProj in new[] { coreProj, lubanProj, scriptingProj })
        {
            var doc = XDocument.Load(pureNetProj);
            var pkgRefs = doc.Descendants("PackageReference")
                .Select(e => e.Attribute("Include")?.Value ?? string.Empty)
                .Where(id => id.Contains("Godot", StringComparison.OrdinalIgnoreCase))
                .ToList();
            Assert.That(pkgRefs, Is.Empty, $"{pureNetProj} 不得引用 Godot 包");

            var projRefs = doc.Descendants("ProjectReference")
                .Select(e => e.Attribute("Include")?.Value ?? string.Empty)
                .ToList();
            var buildDir = Path.GetFullPath(Path.Combine(frameDir, "build")) + Path.DirectorySeparatorChar;
            foreach (var pr in projRefs)
            {
                var resolved = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(pureNetProj)!, pr));
                Assert.That(
                    resolved.StartsWith(buildDir, StringComparison.OrdinalIgnoreCase),
                    Is.True,
                    $"{pureNetProj} 禁止引用框架 build 目录外的工程：{pr}");
            }
        }

        // 统计 Src/frame 下全部 .cs（排除 bin/obj/mvc/Generators），断言恰好被一个构建目标编译。
        var allFrameFiles = Directory.EnumerateFiles(frameDir, "*.cs", SearchOption.AllDirectories)
            .Select(p => Path.GetFullPath(p))
            .Where(p =>
            {
                var rel = Path.GetRelativePath(frameDir, p).Replace('\\', '/');
                return !rel.Contains("/bin/", StringComparison.OrdinalIgnoreCase)
                    && !rel.StartsWith("bin/", StringComparison.OrdinalIgnoreCase)
                    && !rel.Contains("/obj/", StringComparison.OrdinalIgnoreCase)
                    && !rel.StartsWith("obj/", StringComparison.OrdinalIgnoreCase)
                    && !rel.StartsWith("mvc/Generators/", StringComparison.OrdinalIgnoreCase);
            })
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var targets = new (string Name, string FilePath)[]
        {
            ("Frame.Core", coreProj),
            ("Frame.Luban", lubanProj),
            ("Frame.Scripting", scriptingProj),
            ("Frame.Godot.props", godotProps),
        };

        var ownership = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, path) in targets)
        {
            var matched = ExpandCompileItems(path, frameDir);
            foreach (var file in matched)
            {
                if (!ownership.TryGetValue(file, out var owners))
                {
                    owners = [];
                    ownership[file] = owners;
                }
                owners.Add(name);
            }
        }

        var missing = allFrameFiles.Where(f => !ownership.ContainsKey(f))
            .Select(f => Path.GetRelativePath(frameDir, f).Replace('\\', '/'))
            .OrderBy(static s => s, StringComparer.Ordinal)
            .ToList();
        var duplicates = ownership.Where(kv => kv.Value.Count > 1)
            .Select(kv => $"{Path.GetRelativePath(frameDir, kv.Key).Replace('\\', '/')}: [{string.Join(", ", kv.Value)}]")
            .OrderBy(static s => s, StringComparer.Ordinal)
            .ToList();

        Assert.That(missing, Is.Empty, "存在未被任何框架构建目标编译的文件：\n" + string.Join("\n", missing));
        Assert.That(duplicates, Is.Empty, "存在被多个框架构建目标重复编译的文件：\n" + string.Join("\n", duplicates));
    }

    [Test]
    public void Framework_does_not_reintroduce_game_specific_contracts()
    {
        var frame = TestRepoPaths.LocateDir(Path.Combine("Src", "frame"));
        var codeViolations = FindViolations(
            frame,
            FrameGameSpecificCode,
            skipDirs: ["bin", "obj"],
            extensions: [".cs", ".props", ".csproj", ".tscn", ".gdshader"],
            skipComments: true);
        var anyLineViolations = FindViolations(
            frame,
            FrameGameSpecificAnyLine,
            skipDirs: ["bin", "obj"],
            extensions: [".cs", ".props", ".csproj", ".tscn", ".gdshader"],
            skipComments: false);

        Assert.That(codeViolations, Is.Empty, "Src/frame 代码/工程文件残留业务契约：\n" + string.Join("\n", codeViolations));
        Assert.That(anyLineViolations, Is.Empty, "Src/frame（含注释/资源）残留项目专属标识：\n" + string.Join("\n", anyLineViolations));
    }

    [Test]
    public void Luban_generated_directory_matches_scripts_and_has_no_nested_duplicates()
    {
        var repoRoot = TestRepoPaths.LocateDir(".");
        var lubanDir = Path.Combine(repoRoot, "Src", "domain", "content", "LubanGenerated");
        Assert.That(Directory.Exists(Path.Combine(lubanDir, "LubanGenerated")), Is.False,
            "LubanGenerated 不得存在双层嵌套目录");

        var tablesFiles = Directory.EnumerateFiles(lubanDir, "Tables.cs", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(lubanDir, p).Replace('\\', '/'))
            .OrderBy(static s => s, StringComparer.Ordinal)
            .ToList();
        Assert.That(tablesFiles, Does.Contain("Json/Tables.cs"));
        Assert.That(tablesFiles.Where(f => !f.Equals("Json/Tables.cs", StringComparison.Ordinal)
            && !f.Equals("Bin/Tables.cs", StringComparison.Ordinal)), Is.Empty,
            "发现意外路径的 Luban Tables.cs：" + string.Join(", ", tablesFiles));

        var genSh = File.ReadAllText(Path.Combine(repoRoot, "Config", "Luban", "gen.sh"));
        var genPs1 = File.ReadAllText(Path.Combine(repoRoot, "Config", "Luban", "gen.ps1"));
        Assert.That(genSh, Does.Contain("Src/domain/content/LubanGenerated/Json"));
        Assert.That(genSh, Does.Contain("Src/domain/content/LubanGenerated/Bin"));
        Assert.That(genPs1, Does.Contain(@"Src\domain\content\LubanGenerated\Json"));
        Assert.That(genPs1, Does.Contain(@"Src\domain\content\LubanGenerated\Bin"));
    }

    private static HashSet<string> ExpandCompileItems(string msbuildFile, string frameDir)
    {
        var baseDir = Path.GetDirectoryName(msbuildFile)!;
        var doc = XDocument.Load(msbuildFile);
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var compile in doc.Descendants("Compile"))
        {
            var includeRaw = compile.Attribute("Include")?.Value;
            if (string.IsNullOrWhiteSpace(includeRaw))
            {
                continue;
            }

            var excludes = (compile.Attribute("Exclude")?.Value ?? string.Empty)
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(p => NormalizePattern(p, baseDir))
                .ToList();

            foreach (var inc in includeRaw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var pattern = NormalizePattern(inc, baseDir);
                foreach (var file in ResolveGlob(pattern, frameDir))
                {
                    if (!excludes.Any(ex => MatchesGlob(file, ex)))
                    {
                        result.Add(file);
                    }
                }
            }
        }

        return result;
    }

    private static string NormalizePattern(string raw, string baseDir)
    {
        var replaced = raw.Replace("$(MSBuildThisFileDirectory)", baseDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);
        var wildcardIndex = replaced.IndexOf('*');
        if (wildcardIndex < 0)
        {
            return Path.GetFullPath(Path.IsPathRooted(replaced) ? replaced : Path.Combine(baseDir, replaced));
        }

        var prefixPart = replaced[..wildcardIndex];
        var lastSep = prefixPart.LastIndexOf(Path.DirectorySeparatorChar);
        var root = lastSep >= 0 ? prefixPart[..(lastSep + 1)] : baseDir + Path.DirectorySeparatorChar;
        var suffix = lastSep >= 0 ? replaced[(lastSep + 1)..] : replaced;
        var resolvedRoot = Path.GetFullPath(Path.IsPathRooted(root) ? root : Path.Combine(baseDir, root));
        if (!resolvedRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            resolvedRoot += Path.DirectorySeparatorChar;
        }
        return resolvedRoot + suffix;
    }

    private static IEnumerable<string> ResolveGlob(string pattern, string frameDir)
    {
        if (!pattern.Contains('*'))
        {
            return File.Exists(pattern) ? [Path.GetFullPath(pattern)] : [];
        }

        var starIdx = pattern.IndexOf('*');
        var sepBefore = pattern.LastIndexOf(Path.DirectorySeparatorChar, starIdx);
        var searchRoot = sepBefore >= 0 ? pattern[..sepBefore] : frameDir;
        if (!Directory.Exists(searchRoot))
        {
            return [];
        }

        return Directory.EnumerateFiles(searchRoot, "*.cs", SearchOption.AllDirectories)
            .Select(Path.GetFullPath)
            .Where(file => MatchesGlob(file, pattern));
    }

    private static bool MatchesGlob(string filePath, string globPattern)
    {
        var normFile = filePath.Replace('\\', '/');
        var normGlob = globPattern.Replace('\\', '/');
        var regexPattern = "^"
            + Regex.Escape(normGlob)
                .Replace(@"\*\*/", "(?:.*/)?")
                .Replace(@"\*\*", ".*")
                .Replace(@"\*", "[^/]*")
            + "$";
        return Regex.IsMatch(normFile, regexPattern, RegexOptions.IgnoreCase);
    }

    private static List<string> FindViolations(
        string rootDir,
        Regex pattern,
        string[] skipDirs,
        string[] extensions,
        bool skipComments)
    {
        var violations = new List<string>();
        var extSet = new HashSet<string>(extensions, StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.EnumerateFiles(rootDir, "*.*", SearchOption.AllDirectories))
        {
            if (!extSet.Contains(Path.GetExtension(file)))
            {
                continue;
            }

            var rel = Path.GetRelativePath(rootDir, file);
            var segments = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (segments.Any(s => skipDirs.Contains(s, StringComparer.OrdinalIgnoreCase)))
            {
                continue;
            }

            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimStart();
                if (skipComments && (line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith("*", StringComparison.Ordinal)))
                {
                    continue;
                }

                if (pattern.IsMatch(lines[i]))
                {
                    violations.Add($"{rel}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        return violations;
    }
}
