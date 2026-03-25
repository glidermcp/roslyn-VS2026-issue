using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml;

using Microsoft.Build.Locator;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: msbuild-locator-net472 <msbuildPath> <projectPath>");
            return 2;
        }

        var msbuildPath = args[0];
        var projectPath = args[1];

        Console.WriteLine($"Process runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
        Console.WriteLine($"MSBuild path argument: {msbuildPath}");
        Console.WriteLine($"Project path: {projectPath}");

        if (!Directory.Exists(msbuildPath))
        {
            Console.Error.WriteLine("MSBuild path does not exist.");
            return 3;
        }

        if (!File.Exists(projectPath))
        {
            Console.Error.WriteLine("Project path does not exist.");
            return 4;
        }

        try
        {
            MSBuildLocator.RegisterMSBuildPath(msbuildPath);
            Console.WriteLine("MSBuildLocator registration: success");

            var buildAssembly = Assembly.Load("Microsoft.Build");
            Console.WriteLine($"Loaded Microsoft.Build from: {buildAssembly.Location}");
            Console.WriteLine($"Loaded Microsoft.Build version: {buildAssembly.GetName().Version}");

            var frameworkAssembly = Assembly.Load("Microsoft.Build.Framework");
            Console.WriteLine($"Loaded Microsoft.Build.Framework from: {frameworkAssembly.Location}");
            Console.WriteLine($"Loaded Microsoft.Build.Framework version: {frameworkAssembly.GetName().Version}");

            ForceXMakeElements(buildAssembly);
            EvaluateProject(buildAssembly, projectPath);
            EvaluateProjectRoslynStyle(buildAssembly, frameworkAssembly, projectPath);

            Console.WriteLine("RESULT: success");
            return 0;
        }
        catch (Exception ex)
        {
            DumpException(ex, "RESULT: failure");
            return 1;
        }
    }

    private static void ForceXMakeElements(Assembly buildAssembly)
    {
        var xmakeElementsType = buildAssembly.GetType("Microsoft.Build.Shared.XMakeElements", throwOnError: true);
        Console.WriteLine($"Triggering XMakeElements static initialization via: {xmakeElementsType.AssemblyQualifiedName}");
        RuntimeHelpers.RunClassConstructor(xmakeElementsType.TypeHandle);
        Console.WriteLine("XMakeElements initialization: success");
    }

    private static void EvaluateProject(Assembly buildAssembly, string projectPath)
    {
        var projectCollectionType = buildAssembly.GetType("Microsoft.Build.Evaluation.ProjectCollection", throwOnError: true);
        var collection = Activator.CreateInstance(projectCollectionType);
        Console.WriteLine($"Created ProjectCollection: {projectCollectionType.FullName}");

        var loadProjectMethod = projectCollectionType.GetMethod("LoadProject", new[] { typeof(string) });
        if (loadProjectMethod is null)
        {
            throw new MissingMethodException(projectCollectionType.FullName, "LoadProject(string)");
        }

        var project = loadProjectMethod.Invoke(collection, new object[] { projectPath });
        Console.WriteLine($"Project evaluation returned instance type: {project?.GetType().FullName ?? "<null>"}");
    }

    private static void EvaluateProjectRoslynStyle(Assembly buildAssembly, Assembly frameworkAssembly, string projectPath)
    {
        var projectCollectionType = buildAssembly.GetType("Microsoft.Build.Evaluation.ProjectCollection", throwOnError: true);
        var projectType = buildAssembly.GetType("Microsoft.Build.Evaluation.Project", throwOnError: true);
        var projectRootElementType = buildAssembly.GetType("Microsoft.Build.Construction.ProjectRootElement", throwOnError: true);
        var projectLoadSettingsType = buildAssembly.GetType("Microsoft.Build.Evaluation.ProjectLoadSettings", throwOnError: true);
        var toolsetDefinitionLocationsType = buildAssembly.GetType("Microsoft.Build.Evaluation.ToolsetDefinitionLocations", throwOnError: true);
        var loggerInterfaceType = frameworkAssembly.GetType("Microsoft.Build.Framework.ILogger", throwOnError: true);

        var globalProperties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["DesignTimeBuild"] = bool.TrueString,
            ["BuildingInsideVisualStudio"] = bool.TrueString,
            ["BuildProjectReferences"] = bool.FalseString,
            ["BuildingProject"] = bool.FalseString,
            ["ProvideCommandLineArgs"] = bool.TrueString,
            ["SkipCompilerExecution"] = bool.TrueString,
            ["ContinueOnError"] = "ErrorAndContinue",
            ["ShouldUnsetParentConfigurationAndPlatform"] = bool.FalseString
        };

        var emptyLoggers = Array.CreateInstance(loggerInterfaceType, 0);
        var toolsetDefinitionLocationsDefault = Enum.Parse(toolsetDefinitionLocationsType, "Default");
        var projectCollection = Activator.CreateInstance(
            projectCollectionType,
            new object[] { globalProperties, emptyLoggers, toolsetDefinitionLocationsDefault });

        Console.WriteLine("Roslyn-style global properties:");
        foreach (var pair in globalProperties)
        {
            Console.WriteLine($"  {pair.Key}={pair.Value}");
        }

        try
        {
            using var fileStream = File.OpenRead(projectPath);
            using var xmlReader = XmlReader.Create(fileStream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            });

            var createProjectRootMethod = projectRootElementType.GetMethod("Create", BindingFlags.Public | BindingFlags.Static, binder: null, new[] { typeof(XmlReader), projectCollectionType }, modifiers: null);
            if (createProjectRootMethod is null)
            {
                throw new MissingMethodException(projectRootElementType.FullName, "Create(XmlReader, ProjectCollection)");
            }

            var projectRoot = createProjectRootMethod.Invoke(null, new object[] { xmlReader, projectCollection });
            projectRootElementType.GetProperty("FullPath")?.SetValue(projectRoot, projectPath);

            var projectLoadSettings = CombineFlags(
                projectLoadSettingsType,
                "RejectCircularImports",
                "IgnoreEmptyImports",
                "IgnoreMissingImports",
                "IgnoreInvalidImports",
                "DoNotEvaluateElementsWithFalseCondition",
                "FailOnUnresolvedSdk");

            var projectConstructor = projectType.GetConstructor(
                new[]
                {
                    projectRootElementType,
                    typeof(IDictionary<string, string>),
                    typeof(string),
                    projectCollectionType,
                    projectLoadSettingsType
                });
            if (projectConstructor is null)
            {
                throw new MissingMethodException(projectType.FullName, ".ctor(ProjectRootElement, IDictionary<string,string>, string, ProjectCollection, ProjectLoadSettings)");
            }

            var project = projectConstructor.Invoke(new[] { projectRoot, null, null, projectCollection, projectLoadSettings });
            Console.WriteLine($"Roslyn-style project evaluation returned instance type: {project?.GetType().FullName ?? "<null>"}");
        }
        finally
        {
            projectCollectionType.GetMethod("UnloadAllProjects", Type.EmptyTypes)?.Invoke(projectCollection, null);
        }
    }

    private static object CombineFlags(Type enumType, params string[] names)
    {
        long value = 0;
        foreach (var name in names)
        {
            value |= Convert.ToInt64(Enum.Parse(enumType, name));
        }

        return Enum.ToObject(enumType, value);
    }

    private static void DumpException(Exception ex, string header)
    {
        Console.Error.WriteLine(header);

        var current = ex;
        var depth = 0;
        while (current is not null)
        {
            Console.Error.WriteLine($"[{depth}] {current.GetType().FullName}: {current.Message}");
            Console.Error.WriteLine(current.StackTrace);
            current = current.InnerException;
            depth++;
        }
    }
}