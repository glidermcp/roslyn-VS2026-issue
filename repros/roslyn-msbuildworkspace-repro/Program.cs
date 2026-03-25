#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Xml.Linq;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        try
        {
            var options = Options.Parse(args);

            Console.WriteLine($"Runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
            Console.WriteLine($"Roslyn MSBuildWorkspace: {typeof(MSBuildWorkspace).Assembly.Location}");
            Console.WriteLine($"BuildHost-netcore: {GetBuildHostDirectory("BuildHost-netcore") ?? "<missing>"}");
            Console.WriteLine($"BuildHost-net472: {GetBuildHostDirectory("BuildHost-net472") ?? "<missing>"}");
            Console.WriteLine($"Requested variant: {options.Variant}");
            Console.WriteLine($"Preferred host for original project: {TryGetPreferredBuildHostKind(options.ProjectPath) ?? "<unknown>"}");
            Console.WriteLine();

            if (string.Equals(options.Variant, "all", StringComparison.OrdinalIgnoreCase))
            {
                var variants = new[]
                {
                    "original",
                    "no-project-references",
                    "no-project-references-no-typescript",
                    "no-project-references-no-service",
                    "no-project-references-no-typescript-no-service",
                    "skeleton"
                };

                var exitCode = 0;
                foreach (var variant in variants)
                {
                    Console.WriteLine(new string('=', 80));
                    var succeeded = await RunSingleAsync(options, variant);
                    if (!succeeded)
                    {
                        exitCode = 1;
                    }

                    Console.WriteLine();
                }

                return exitCode;
            }

            return await RunSingleAsync(options, options.Variant) ? 0 : 1;
        }
        catch (Exception ex)
        {
            DumpException(ex, "FATAL");
            return 2;
        }
    }

    private static async Task<bool> RunSingleAsync(Options options, string variant)
    {
        using var input = VariantInput.Create(options.ProjectPath, variant);

        Console.WriteLine($"Variant: {variant}");
        Console.WriteLine($"Project path: {input.ProjectPath}");
        Console.WriteLine($"Preferred host: {TryGetPreferredBuildHostKind(input.ProjectPath) ?? "<unknown>"}");

        using var workspace = MSBuildWorkspace.Create();
        var failures = new List<WorkspaceDiagnostic>();
        workspace.RegisterWorkspaceFailedHandler(eventArgs =>
        {
            failures.Add(eventArgs.Diagnostic);
            Console.WriteLine($"[workspace:{eventArgs.Diagnostic.Kind}] {eventArgs.Diagnostic.Message}");
        });

        try
        {
            var project = await workspace.OpenProjectAsync(input.ProjectPath);
            Console.WriteLine($"RESULT: success; documents={project.Documents.Count()}; metadataReferences={project.MetadataReferences.Count()}");
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine("RESULT: failure");
            DumpException(ex, "LOAD FAILURE");
            return false;
        }
        finally
        {
            if (failures.Count > 0)
            {
                Console.WriteLine("Workspace diagnostics summary:");
                foreach (var diagnostic in failures)
                {
                    Console.WriteLine($"  - {diagnostic.Kind}: {diagnostic.Message}");
                }
            }
        }
    }

    private static string? TryGetPreferredBuildHostKind(string projectPath)
    {
        try
        {
            var msBuildAssembly = typeof(MSBuildWorkspace).Assembly;
            var managerType = msBuildAssembly.GetType("Microsoft.CodeAnalysis.MSBuild.BuildHostProcessManager", throwOnError: false);
            var getKindForProjectMethod = managerType?.GetMethod(
                "GetKindForProject",
                BindingFlags.Public | BindingFlags.Static,
                binder: null,
                new[] { typeof(string) },
                modifiers: null);
            var kind = getKindForProjectMethod?.Invoke(null, new object[] { projectPath });
            return kind?.ToString();
        }
        catch
        {
            return null;
        }
    }

    private static string? GetBuildHostDirectory(string folderName)
    {
        var assemblyPath = typeof(MSBuildWorkspace).Assembly.Location;
        if (string.IsNullOrWhiteSpace(assemblyPath))
        {
            return null;
        }

        var baseDirectory = Path.GetDirectoryName(assemblyPath);
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            return null;
        }

        var buildHostDirectory = Path.Combine(baseDirectory, folderName);
        return Directory.Exists(buildHostDirectory) ? buildHostDirectory : null;
    }

    private static void DumpException(Exception ex, string header)
    {
        Console.WriteLine(header);

        var current = ex;
        var depth = 0;
        while (current is not null)
        {
            Console.WriteLine($"[{depth}] {current.GetType().FullName}: {current.Message}");
            Console.WriteLine(current.StackTrace);
            current = current.InnerException;
            depth++;
        }
    }

    private sealed class VariantInput : IDisposable
    {
        private VariantInput(string projectPath, string? tempRoot)
        {
            ProjectPath = projectPath;
            TempRoot = tempRoot;
        }

        public string ProjectPath { get; }
        public string? TempRoot { get; }

        public static VariantInput Create(string originalProjectPath, string variant)
        {
            if (string.Equals(variant, "original", StringComparison.OrdinalIgnoreCase))
            {
                return new VariantInput(originalProjectPath, tempRoot: null);
            }

            var originalProjectDirectory = Path.GetDirectoryName(originalProjectPath)
                ?? throw new InvalidOperationException("Project directory is unavailable.");
            var tempRoot = Path.Combine(Path.GetTempPath(), "glider-repros", "roslyn-msbuildworkspace", Guid.NewGuid().ToString("N"));
            var targetProjectDirectory = Path.Combine(tempRoot, Path.GetFileName(originalProjectDirectory));
            CopyDirectory(originalProjectDirectory, targetProjectDirectory);

            var targetProjectPath = Path.Combine(targetProjectDirectory, Path.GetFileName(originalProjectPath));
            var projectDocument = XDocument.Load(targetProjectPath, LoadOptions.PreserveWhitespace);
            ApplyVariant(projectDocument, variant);
            projectDocument.Save(targetProjectPath);

            if (variant.Contains("skeleton", StringComparison.OrdinalIgnoreCase))
            {
                File.WriteAllText(
                    Path.Combine(targetProjectDirectory, "Class1.cs"),
                    "public sealed class Class1 { }" + Environment.NewLine);
            }

            return new VariantInput(targetProjectPath, tempRoot);
        }

        public void Dispose()
        {
            if (string.IsNullOrWhiteSpace(TempRoot))
            {
                return;
            }

            try
            {
                if (Directory.Exists(TempRoot))
                {
                    Directory.Delete(TempRoot, recursive: true);
                }
            }
            catch
            {
            }
        }

        private static void ApplyVariant(XDocument document, string variant)
        {
            if (variant.Contains("skeleton", StringComparison.OrdinalIgnoreCase))
            {
                ApplySkeleton(document);
                return;
            }

            RemoveProjectReferences(document);

            if (variant.Contains("no-typescript", StringComparison.OrdinalIgnoreCase))
            {
                RemoveTypeScriptImportsAndPackages(document);
            }

            if (variant.Contains("no-service", StringComparison.OrdinalIgnoreCase))
            {
                RemoveServiceItems(document);
            }
        }

        private static void ApplySkeleton(XDocument document)
        {
            RemoveTypeScriptImportsAndPackages(document);
            RemoveProjectReferences(document);
            RemoveServiceItems(document);

            var itemGroups = document.Root?
                .Elements()
                .Where(static element => element.Name.LocalName == "ItemGroup")
                .ToList();
            if (itemGroups is not null)
            {
                foreach (var itemGroup in itemGroups)
                {
                    itemGroup.Remove();
                }
            }

            var prePostBuildProperties = document
                .Descendants()
                .Where(static element =>
                    element.Name.LocalName == "PreBuildEvent" ||
                    element.Name.LocalName == "PostBuildEvent")
                .ToList();
            foreach (var element in prePostBuildProperties)
            {
                element.Remove();
            }

            var root = document.Root ?? throw new InvalidOperationException("Project root is missing.");
            root.Add(new XElement(root.Name.Namespace + "ItemGroup",
                new XElement(root.Name.Namespace + "Compile",
                    new XAttribute("Include", "Class1.cs"))));
        }

        private static void RemoveProjectReferences(XDocument document)
        {
            RemoveElements(document, static element => element.Name.LocalName == "ProjectReference");
        }

        private static void RemoveServiceItems(XDocument document)
        {
            RemoveElements(document, static element => element.Name.LocalName == "Service");
        }

        private static void RemoveTypeScriptImportsAndPackages(XDocument document)
        {
            RemoveElements(document, static element =>
                element.Name.LocalName == "Import" &&
                (element.Attribute("Project")?.Value.Contains("Microsoft.TypeScript", StringComparison.OrdinalIgnoreCase) ?? false));

            RemoveElements(document, static element =>
                element.Name.LocalName == "PackageReference" &&
                string.Equals(element.Attribute("Include")?.Value, "Microsoft.TypeScript.MSBuild", StringComparison.OrdinalIgnoreCase));

            RemoveElements(document, static element =>
                element.Name.LocalName == "Import" &&
                (element.Attribute("Project")?.Value.Contains("TypeScript.targets", StringComparison.OrdinalIgnoreCase) ?? false));
        }

        private static void RemoveElements(XDocument document, Func<XElement, bool> predicate)
        {
            var elements = document.Descendants().Where(predicate).ToList();
            foreach (var element in elements)
            {
                element.Remove();
            }
        }

        private static void CopyDirectory(string sourceDirectory, string targetDirectory)
        {
            Directory.CreateDirectory(targetDirectory);

            foreach (var filePath in Directory.GetFiles(sourceDirectory))
            {
                File.Copy(filePath, Path.Combine(targetDirectory, Path.GetFileName(filePath)), overwrite: true);
            }

            foreach (var directoryPath in Directory.GetDirectories(sourceDirectory))
            {
                CopyDirectory(directoryPath, Path.Combine(targetDirectory, Path.GetFileName(directoryPath)));
            }
        }
    }

    private sealed class Options
    {
        private Options(string projectPath, string variant)
        {
            ProjectPath = projectPath;
            Variant = variant;
        }

        public string ProjectPath { get; }
        public string Variant { get; }

        public static Options Parse(string[] args)
        {
            if (args.Length == 0)
            {
                throw new InvalidOperationException("Usage: roslyn-msbuildworkspace-repro <projectPath> [--variant <name>|all]");
            }

            string? projectPath = null;
            var variant = "original";

            for (var index = 0; index < args.Length; index++)
            {
                var arg = args[index];
                if (string.Equals(arg, "--variant", StringComparison.OrdinalIgnoreCase))
                {
                    index++;
                    if (index >= args.Length)
                    {
                        throw new InvalidOperationException("Missing value for --variant.");
                    }

                    variant = args[index];
                    continue;
                }

                if (projectPath is null)
                {
                    projectPath = arg;
                    continue;
                }

                throw new InvalidOperationException($"Unexpected argument: {arg}");
            }

            if (string.IsNullOrWhiteSpace(projectPath) || !File.Exists(projectPath))
            {
                throw new FileNotFoundException("Project path does not exist.", projectPath);
            }

            return new Options(projectPath, variant);
        }
    }
}