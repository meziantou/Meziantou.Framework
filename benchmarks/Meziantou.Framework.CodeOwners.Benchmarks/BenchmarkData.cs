using System.Text;

#pragma warning disable CA5394 // The data of the benchmarks is not security sensitive

namespace Meziantou.Framework.CodeOwners.Benchmarks;

/// <summary>Builds CODEOWNERS files and paths shaped like the ones of a large monorepo.</summary>
internal static class BenchmarkData
{
    private static readonly string[] Areas = ["app", "lib", "ee/app", "ee/lib", "spec", "ee/spec", "config", "db", "doc", "scripts"];
    private static readonly string[] Layers = ["models", "controllers", "services", "workers", "finders", "graphql", "policies", "serializers", "views", "assets/javascripts"];
    private static readonly string[] Components = ["auth", "billing", "ci", "issues", "merge_requests", "packages", "pages", "projects", "groups", "search", "security", "users", "wikis", "webhooks", "notifications", "import"];
    private static readonly string[] Extensions = [".rb", ".rb", ".rb", ".js", ".vue", ".md", ".yml", ".haml", ".graphql", ".sql"];

    /// <summary>A GitLab file: a default section, then sections of 20 to 40 entries, some of them merged with an earlier section of the same name written with another case, and a few exclusions.</summary>
    public static string CreateGitLabFile()
    {
        var sb = new StringBuilder();
        sb.Append("* @maintainers\n");
        sb.Append("/.gitlab/ @ci-team\n");
        sb.Append("/doc/ @docs-team\n");
        sb.Append("*.md @tech-writers\n");
        sb.Append('\n');

        string[] sections = ["Backend", "Frontend", "Database", "Documentation", "Security", "QA", "backend", "Infrastructure", "frontend", "Compliance", "Analytics", "BACKEND"];
        for (var sectionIndex = 0; sectionIndex < sections.Length; sectionIndex++)
        {
            var section = sections[sectionIndex];
            sb.Append(sectionIndex % 3 is 2 ? "^[" : "[").Append(section).Append("] @").Append(section.ToLowerInvariant()).Append("-team\n");

            var componentCount = 20 + (sectionIndex * 7 % 21);
            for (var i = 0; i < componentCount; i++)
            {
                var area = Areas[(sectionIndex + i) % Areas.Length];
                var layer = Layers[(sectionIndex * 3 + i) % Layers.Length];
                var component = Components[(sectionIndex * 5 + i) % Components.Length];
                switch (i % 5)
                {
                    case 0:
                        sb.Append('/').Append(area).Append('/').Append(layer).Append('/').Append(component).Append("/ @").Append(component).Append("-owners\n");
                        break;
                    case 1:
                        sb.Append('/').Append(area).Append("/**/").Append(component).Append("_*").Append(Extensions[i % Extensions.Length]).Append(" @").Append(component).Append("-owners\n");
                        break;
                    case 2:
                        sb.Append('/').Append(area).Append('/').Append(layer).Append("/ @").Append(section.ToLowerInvariant()).Append("-reviewers\n");
                        break;
                    case 3:
                        sb.Append('*').Append(Extensions[(sectionIndex + i) % Extensions.Length]).Append('\n');
                        break;
                    default:
                        sb.Append("**/").Append(component).Append("/ @").Append(component).Append("-maintainers\n");
                        break;
                }
            }

            if (sectionIndex % 4 is 1)
            {
                sb.Append("!/").Append(Areas[sectionIndex % Areas.Length]).Append('/').Append(Layers[sectionIndex % Layers.Length]).Append("/\n");
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>A GitHub file with the entries of the GitLab file, without the sections and the exclusions.</summary>
    public static string CreateGitHubFile()
    {
        var sb = new StringBuilder();
        foreach (var line in CreateGitLabFile().Split('\n'))
        {
            if (line.StartsWith('[', StringComparison.Ordinal) || line.StartsWith('^', StringComparison.Ordinal) || line.StartsWith('!', StringComparison.Ordinal))
                continue;

            // Every GitHub entry needs an owner
            sb.Append(line);
            if (line.Length > 0 && !line.Contains('@', StringComparison.Ordinal))
            {
                sb.Append(" @default-team");
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    public static string[] CreatePaths(int count)
    {
        var random = new Random(42);
        var paths = new string[count];
        for (var i = 0; i < paths.Length; i++)
        {
            var sb = new StringBuilder();
            switch (random.Next(10))
            {
                case 0:
                    sb.Append(Pick(random, ["README.md", "Gemfile", "package.json", ".gitlab/ci/rules.gitlab-ci.yml", "CHANGELOG.md"]));
                    break;
                default:
                    sb.Append(Pick(random, Areas)).Append('/').Append(Pick(random, Layers)).Append('/');
                    var component = Pick(random, Components);
                    sb.Append(component).Append('/');
                    for (var depth = random.Next(3); depth > 0; depth--)
                    {
                        sb.Append(Pick(random, ["concerns", "helpers", "v2", "internal", "shared"])).Append('/');
                    }

                    sb.Append(random.Next(2) is 0 ? component + "_" : "").Append(Pick(random, ["base", "create", "update", "destroy", "list", "show", "index"])).Append(Pick(random, Extensions));
                    break;
            }

            paths[i] = sb.ToString();
        }

        return paths;
    }

    private static string Pick(Random random, string[] values) => values[random.Next(values.Length)];
}
