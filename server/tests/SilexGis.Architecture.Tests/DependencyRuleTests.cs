// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using NetArchTest.Rules;
using Shouldly;
using SilexGis.Api.Features.PhotoLibraries;
using SilexGis.Domain;
using SilexGis.Infrastructure;
using SilexGis.Infrastructure.Pipelines.Planning;
using SilexGis.PipelineLint;

namespace SilexGis.Architecture.Tests;

/// <summary>
/// Layer dependency rules: Domain depends on nothing; the pipeline-file library on Domain and two
/// packages; Infrastructure on Domain and that library; Api on all of them; the command-line
/// pipeline checker on Domain and the pipeline-file library only, and nothing on it.
/// These tests are a hard quality floor — if one fails, the design is wrong. Fix the design;
/// never weaken or delete a rule here to make a build pass.
/// </summary>
public class DependencyRuleTests
{
    [Fact]
    public void Domain_depends_on_no_other_layer_and_no_web_or_data_framework()
    {
        var result = Types.InAssembly(typeof(Visibility).Assembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "SilexGis.Infrastructure",
                "SilexGis.Api",
                "Microsoft.EntityFrameworkCore",
                "Microsoft.AspNetCore")
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(FailureMessage(result));
    }

    [Fact]
    public void Infrastructure_does_not_depend_on_api()
    {
        var result = Types.InAssembly(typeof(InfrastructureMarker).Assembly)
            .ShouldNot()
            .HaveDependencyOn("SilexGis.Api")
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(FailureMessage(result));
    }

    [Fact]
    public void The_pipeline_file_library_references_the_domain_and_its_two_packages_only()
    {
        // The library exists so that a program can check a pipeline file without carrying the
        // infrastructure layer: whatever it references is published beside that program. So the
        // rule is on references, read twice. The build's dependency manifest lists what the project
        // declares, used or not; the compiled file lists what its code names. Neither may name a
        // SilexGIS assembly but the domain, and the manifest names exactly three dependencies.
        var library = typeof(PipelineFileValidator).Assembly;
        library.GetName().Name.ShouldBe(PipelineFilesProject);

        ProjectDependencies(PipelineFilesProject).Order(StringComparer.Ordinal).ToArray().ShouldBe(
            new[] { "JsonSchema.Net", DomainProject, YamlPackage },
            customMessage: "The pipeline-file library declares a dependency beyond the domain and its two packages.");

        var ours = library.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(n => n.StartsWith("SilexGis.", StringComparison.Ordinal) || n == "SilexGis")
            .ToArray();
        ours.ShouldBe(new[] { DomainProject }, customMessage: "The pipeline-file library's code names a SilexGIS assembly other than the domain.");

        // Its types keep the infrastructure namespace they had before the library existed, so a rule
        // on that namespace cannot tell them from infrastructure's own: the two reference checks
        // above are what keep infrastructure out. This one keeps the web, data and ORM frameworks
        // out, whose namespaces are their own.
        var result = Types.InAssembly(library)
            .ShouldNot()
            .HaveDependencyOnAny(
                "SilexGis.Api",
                "Microsoft.EntityFrameworkCore",
                "Microsoft.AspNetCore",
                "Npgsql",
                "Dapper")
            .GetResult();
        result.IsSuccessful.ShouldBeTrue(FailureMessage(result));
    }

    [Fact]
    public void Only_infrastructure_the_checker_and_tests_reference_the_pipeline_file_library()
    {
        // The domain must stay below it, and the application reaches it through infrastructure.
        typeof(Visibility).Assembly.GetReferencedAssemblies()
            .ShouldNotContain(a => a.Name == PipelineFilesProject, "The domain references the pipeline-file library.");

        ProjectsDependingOn(PipelineFilesProject)
            .Where(p => !p.EndsWith(".Tests", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray()
            .ShouldBe(
                PipelineFilesConsumers,
                customMessage: "Only the infrastructure layer and the command-line checker may reference the pipeline-file library.");
    }

    /// <summary>The library holding the pipeline file's reader and validator.</summary>
    private const string PipelineFilesProject = "SilexGis.Pipelines.Files";

    private const string DomainProject = "SilexGis.Domain";

    /// <summary>Every project but a test project that may reference the pipeline-file library, in order.</summary>
    private static readonly string[] PipelineFilesConsumers = ["SilexGis.Infrastructure", CheckerProject];

    /// <summary>The command-line pipeline checker, by its assembly's name.</summary>
    private const string CheckerProject = "silexgis-pipeline-lint";

    [Fact]
    public void The_pipeline_checker_references_the_domain_and_the_pipeline_file_library_and_nothing_else()
    {
        // The checker is published into an image clubs run over their own repositories, and what it
        // references is what that image holds. Two references and no package of its own: the domain
        // and the reader and validator. Read from the manifest (declared) and the compiled file (used).
        var checker = typeof(LintProgram).Assembly;
        checker.GetName().Name.ShouldBe(CheckerProject);

        ProjectDependencies(CheckerProject).Order(StringComparer.Ordinal).ToArray().ShouldBe(
            new[] { DomainProject, PipelineFilesProject },
            customMessage: "The pipeline checker declares a reference beyond the domain and the pipeline-file library.");

        checker.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(n => n.StartsWith("SilexGis", StringComparison.Ordinal) || n.StartsWith("Therion", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray()
            .ShouldBeSubsetOf(new[] { DomainProject, PipelineFilesProject });

        var result = Types.InAssembly(checker)
            .ShouldNot()
            .HaveDependencyOnAny(
                "SilexGis.Api",
                "SilexGis.Infrastructure.Persistence",
                "Microsoft.EntityFrameworkCore",
                "Microsoft.AspNetCore",
                "System.Net.Http",
                "System.Net.Sockets")
            .GetResult();
        result.IsSuccessful.ShouldBeTrue(FailureMessage(result));
    }

    [Fact]
    public void Nothing_but_tests_references_the_pipeline_checker()
    {
        // A leaf, like the application: a project that referenced it would be one more way for the
        // checker's code to run where it was not meant to, and for its references to grow unseen.
        ProjectsDependingOn(CheckerProject)
            .Where(p => !p.EndsWith(".Tests", StringComparison.Ordinal))
            .ShouldBeEmpty("A project references the pipeline checker.");
    }

    /// <summary>What <paramref name="project"/> declares in this test's dependency manifest: its packages and projects, by name.</summary>
    private static HashSet<string> ProjectDependencies(string project)
    {
        using var document = ReadManifest();
        foreach (var target in document.RootElement.GetProperty("targets").EnumerateObject())
        {
            foreach (var library in target.Value.EnumerateObject())
            {
                if (library.Name.Split('/')[0] == project)
                {
                    return library.Value.TryGetProperty("dependencies", out var dependencies)
                        ? dependencies.EnumerateObject().Select(d => d.Name).ToHashSet(StringComparer.Ordinal)
                        : new HashSet<string>(StringComparer.Ordinal);
                }
            }
        }

        throw new ShouldAssertException($"{project} is not in the dependency manifest, so nothing about its references can be asserted.");
    }

    /// <summary>The projects in this test's dependency manifest that declare <paramref name="dependency"/> themselves.</summary>
    private static HashSet<string> ProjectsDependingOn(string dependency)
    {
        using var document = ReadManifest();
        var depending = new HashSet<string>(StringComparer.Ordinal);
        foreach (var target in document.RootElement.GetProperty("targets").EnumerateObject())
        {
            foreach (var library in target.Value.EnumerateObject())
            {
                if (library.Value.TryGetProperty("dependencies", out var dependencies)
                    && dependencies.EnumerateObject().Any(d => d.Name == dependency))
                {
                    depending.Add(library.Name.Split('/')[0]);
                }
            }
        }

        return depending;
    }

    private static System.Text.Json.JsonDocument ReadManifest()
    {
        var manifest = Path.Combine(
            AppContext.BaseDirectory,
            typeof(DependencyRuleTests).Assembly.GetName().Name + ".deps.json");
        File.Exists(manifest).ShouldBeTrue($"No dependency manifest at {manifest}.");
        return System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifest));
    }

    [Fact]
    public void Feature_slices_do_not_read_user_rows_directly()
    {
        // What a caller may see of another user is a rule, applied in one place. A slice that
        // projects a user column reaches the Identity namespace to do it, so this makes an
        // overlooked or newly added path fail the build instead of review.
        //
        // Two slices are legitimately exempt: Me owns the account holder's own data, and Users
        // owns the directory — both go through the shared resolver for anyone else's profile.
        var result = Types.InAssembly(typeof(Program).Assembly)
            .That()
            .ResideInNamespaceStartingWith("SilexGis.Api.Features")
            .And()
            .DoNotResideInNamespaceStartingWith("SilexGis.Api.Features.Me")
            .And()
            .DoNotResideInNamespaceStartingWith("SilexGis.Api.Features.Users")
            .ShouldNot()
            .HaveDependencyOn("SilexGis.Infrastructure.Identity")
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(FailureMessage(result));
    }

    [Fact]
    public void Domain_does_not_depend_on_the_raster_library()
    {
        // Reading pixels out of a file is a native library's job and it belongs behind the
        // infrastructure seam. Domain says what a height means and what may be told to whom; it
        // must not know what a dataset handle is. The rule matters more than most here because the
        // library's handles fault the whole process rather than throwing when they are misused, so
        // a domain type holding one turns a rule into an abort — and because nothing else stops it:
        // adding the package to the domain project would compile perfectly well.
        var result = Types.InAssembly(typeof(Visibility).Assembly)
            .ShouldNot()
            .HaveDependencyOnAny("OSGeo", "MaxRev")
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(FailureMessage(result));
    }

    [Fact]
    public void Only_infrastructure_reaches_the_client_that_opens_a_device_archive()
    {
        // A phone's export archive is somebody else's database file, opened with somebody else's
        // engine, and reading one is infrastructure work of exactly the kind the raster rule above
        // describes. Two layers are named rather than one: Domain must not know what a connection
        // is, and the API must not open an archive behind the import service's back — the service
        // is where the read-only mode, the query-only session and the size ceiling live, and a
        // second caller opening its own connection would have none of them.
        var domain = Types.InAssembly(typeof(Visibility).Assembly)
            .ShouldNot()
            .HaveDependencyOnAny("Microsoft.Data.Sqlite", "SQLitePCLRaw")
            .GetResult();
        domain.IsSuccessful.ShouldBeTrue(FailureMessage(domain));

        var api = Types.InAssembly(typeof(PhotoLibraryEndpoints).Assembly)
            .ShouldNot()
            .HaveDependencyOnAny("Microsoft.Data.Sqlite", "SQLitePCLRaw")
            .GetResult();
        api.IsSuccessful.ShouldBeTrue(FailureMessage(api));
    }

    [Fact]
    public void Domain_does_not_depend_on_the_survey_format_readers()
    {
        // The readers for the compiled survey formats parse untrusted uploaded bytes, which is
        // infrastructure work. Domain holds rules, not file formats, and a cave model coming
        // straight from a parser must be translated into this project's own types before any
        // rule sees it — otherwise the shape of somebody else's file format becomes the shape of
        // the domain.
        //
        // One module of that library is let in, by name, and no other: the orientation
        // statistics (azimuth folding, poles, the equal-area net, Kamb density, Watson's U²). It
        // knows no file format and references nothing but the base class library — the rule after
        // this one holds it to that — so the domain taking it takes arithmetic, not a format.
        // Written as an allow-list of one assembly, not as a list of the modules that are
        // forbidden: a module the library adds next year is forbidden here without anybody having
        // to remember to name it.
        var domain = typeof(Visibility).Assembly;

        var therionAssemblies = domain.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(IsTherionName)
            .Where(name => !string.Equals(name, OrientationModule, StringComparison.Ordinal))
            .ToArray();
        therionAssemblies.ShouldBeEmpty(
            "Domain references survey-library assemblies other than the orientation statistics: "
            + string.Join(", ", therionAssemblies));

        // The positive half, so the check above cannot pass by reading nothing: the domain does
        // name the module's types today. When it stops, the exception has no reason left to exist
        // and this rule should go back to forbidding the whole library.
        var reached = TherionTypesReferencedBy(domain);
        reached.ShouldContain(full => full.StartsWith(OrientationModule + ".", StringComparison.Ordinal));

        var therionTypes = reached
            .Where(full => !full.StartsWith(OrientationModule + ".", StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
        therionTypes.ShouldBeEmpty(
            "Domain names survey-library types outside the orientation statistics: "
            + string.Join(", ", therionTypes));
    }

    [Fact]
    public void The_orientation_statistics_module_references_only_the_base_class_library()
    {
        // The domain may reach the orientation statistics only because that module brings nothing
        // with it. If it ever gained a reference — another module of the survey library, a
        // package — the domain would inherit it through the one door the rule above leaves open,
        // with every other test still green. So the module's own references are closed too: the
        // runtime's assemblies, and those only as the runtime ships them (Microsoft's signing keys),
        // so a package that merely calls itself "System.Something" does not pass.
        var module = typeof(Therion.Orientation.Azimuth).Assembly;
        module.GetName().Name.ShouldBe(OrientationModule);

        var references = module.GetReferencedAssemblies();
        references.ShouldNotBeEmpty();

        var foreign = references
            .Where(a => !IsRuntimeAssembly(a))
            .Select(a => a.FullName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        foreign.ShouldBeEmpty(
            $"{OrientationModule} references assemblies outside the base class library: "
            + string.Join(", ", foreign)
            + ". The domain is allowed to depend on this module only while it depends on nothing.");
    }

    /// <summary>The one survey-library module the domain may reach.</summary>
    private const string OrientationModule = "Therion.Orientation";

    /// <summary>The public-key tokens the .NET runtime's own assemblies are signed with.</summary>
    private static readonly HashSet<string> RuntimePublicKeyTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "b03f5f7f11d50a3a",
        "b77a5c561934e089",
        "cc7b13ffcd2ddd51",
        "7cec85d7bea7798e",
    };

    private static bool IsTherionName(string name) =>
        name is "Therion" || name.StartsWith("Therion.", StringComparison.Ordinal);

    private static bool IsRuntimeAssembly(AssemblyName assembly)
    {
        var name = assembly.Name ?? string.Empty;
        var named = name is "System" or "mscorlib" or "netstandard"
            || name.StartsWith("System.", StringComparison.Ordinal);
        var token = assembly.GetPublicKeyToken();
        var signed = token is { Length: > 0 } && RuntimePublicKeyTokens.Contains(Convert.ToHexString(token));
        return named && signed;
    }

    [Fact]
    public void Api_does_not_depend_on_the_survey_format_readers()
    {
        // Endpoints speak in this application's own types. Reading a survey file happens behind
        // the infrastructure seam that owns the job, so a handler cannot quietly grow a
        // dependency on a file format by accepting a parsed model as a parameter.
        var result = Types.InAssembly(typeof(Program).Assembly)
            .ShouldNot()
            .HaveDependencyOn("Therion")
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(FailureMessage(result));
    }

    [Fact]
    public void Nothing_reaches_the_survey_library_code_that_starts_an_external_process()
    {
        // The referenced survey library is taken whole, and part of it exists to drive Blender:
        // it locates an executable on the host and runs it. Nothing here wants that, and a web
        // application that can be talked into starting a local process from an uploaded file is
        // a different kind of program than this one. Reading the parsers does not require it, so
        // assert the rest stays unreachable rather than trusting that nobody calls it. (The library
        // has since moved its Blender runner into an assembly of its own, and the rule after this
        // one keeps that assembly out of the build altogether; this list still judges every type
        // of every module that is taken, the compiler's among them.)
        //
        // One process is let through, deliberately and by name: the Therion compiler, which turns a
        // survey uploaded from a field device into its models and drawings. It is started only
        // inside a sandbox, and a rule further down confines the types that start it to the
        // single class that applies the sandbox — the allow-list says which types, that rule says
        // from where.
        //
        // This reads compiled IL, so it catches use rather than reference — the project
        // reference itself is reviewed by eye. Never write this as an exclusion of the library
        // from the two rules above: an exclusion would hide exactly the violation worth catching.
        //
        // The rule is stated the other way round — an allow-list — and that inversion is the
        // point. Naming the dangerous types one by one was the obvious way to write it, and it
        // covered only what somebody had thought of: the module holding the reader for what a
        // compilation printed keeps the reader, a type that locates an executable and runs it, a
        // type that compiles by starting the compiler, and a type that hands a path to the desktop
        // shell to open, all in one flat namespace. A deny-list can exclude those four. It cannot
        // exclude the fifth that arrives in the next upstream release, so a submodule bump could
        // re-open this seam with every test still green — and the seam is what keeps an uploaded
        // survey file from starting a process on the server.
        //
        // So instead: every Therion type any SilexGIS assembly reaches for must appear below.
        // A new one fails this test until somebody looks at it and says what it is. That turns a
        // silent widening into a deliberate one, which is the only version of this rule that
        // survives an upstream release nobody read.
        //
        // Read from the compiled IL's type-reference table rather than through the rule library,
        // because the question here is "what does this assembly name?" rather than "does it name
        // this?", and only the former can be checked against a closed set.
        foreach (var assembly in new[]
                 {
                     typeof(Visibility).Assembly,
                     typeof(InfrastructureMarker).Assembly,
                     typeof(Program).Assembly,
                     // The compiler service compiles through the same runner, and is held to the
                     // same rules as the application: it names no Therion type of its own.
                     typeof(SilexGis.TherionService.TherionServiceHost).Assembly,
                     // So is the analysis service, which shares the infrastructure layer.
                     typeof(SilexGis.WhiteboxService.WhiteboxServiceHost).Assembly,
                     // And the pipeline file's reader and validator, which infrastructure references,
                     // and the command-line checker built from them.
                     typeof(PipelineFileValidator).Assembly,
                     typeof(LintProgram).Assembly,
                 })
        {
            var reached = TherionTypesReferencedBy(assembly);
            var unexpected = reached.Except(AllowedTherionTypes, StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal).ToArray();

            unexpected.ShouldBeEmpty(
                $"{assembly.GetName().Name} reaches Therion types that no rule here has passed: "
                + string.Join(", ", unexpected)
                + ". If one of them reads or models survey data, add it to the allow-list. If it "
                + "locates an executable, starts a process or opens a shell, it does not belong in "
                + "a web application and the call is the thing to remove.");
        }
    }

    [Fact]
    public void Nothing_here_references_the_survey_library_module_that_runs_Blender()
    {
        // The survey library keeps everything that finds a Blender executable and starts it in an
        // assembly of its own, and its readers and geometry do not reference that assembly. So the
        // rule above has a coarser twin that does not depend on anybody reading a type list: the
        // assembly is in nothing this application builds. The type allow-list still stands — it
        // judges every type that is used; this judges the assembly before any type of it is.
        //
        // Two readings, because each sees what the other cannot. The compiled references, followed
        // through every survey-library assembly they lead to, are what the running program loads,
        // whichever module brings it in. But the compiler leaves out a reference no code uses, so a
        // project reference added and not yet called is invisible there; the build's dependency
        // manifest lists every project the build pulled in, used or not, and closes that gap.
        var loaded = TherionAssembliesReachedFrom(
            typeof(Visibility).Assembly,
            typeof(InfrastructureMarker).Assembly,
            typeof(PipelineFileValidator).Assembly,
            typeof(LintProgram).Assembly,
            typeof(Program).Assembly,
            typeof(SilexGis.TherionService.TherionServiceHost).Assembly,
            typeof(SilexGis.WhiteboxService.WhiteboxServiceHost).Assembly);

        // The positive half, so the walk cannot pass by finding nothing: the readers are reached.
        loaded.ShouldContain(SurveyModelModule);
        loaded.ShouldNotContain(
            BlenderExecutionModule,
            "A SilexGIS assembly reaches the survey library's Blender runner, through: "
            + string.Join(", ", loaded.OrderBy(n => n, StringComparer.Ordinal))
            + ". Nothing in a web application may start Blender; remove whatever brought it in.");

        var built = ProjectsInBuildManifest();
        built.ShouldContain(SurveyModelModule);
        built.ShouldNotContain(
            BlenderExecutionModule,
            "The build pulls in the survey library's Blender runner. No project here may reference "
            + $"{BlenderExecutionModule}, directly or through another module of the library.");
    }

    [Fact]
    public void Only_the_pipeline_file_library_references_the_yaml_package_and_never_its_object_model()
    {
        // A repository's pipeline file is read as a stream of parser events, and the reader
        // refuses anchors, aliases, tags and merge keys itself. The package's representation model,
        // serializer and deserializer resolve aliases and merge keys by design — a few lines of
        // YAML can expand into gigabytes — so the only safe use of them is none: a type of either
        // namespace named anywhere fails here, before any review has to notice it.
        string[] objectModel = ["YamlDotNet.Serialization", "YamlDotNet.RepresentationModel"];
        Assembly[] ours =
        [
            typeof(Visibility).Assembly,
            typeof(InfrastructureMarker).Assembly,
            typeof(PipelineFileValidator).Assembly,
            typeof(LintProgram).Assembly,
            typeof(Program).Assembly,
            typeof(SilexGis.TherionService.TherionServiceHost).Assembly,
            typeof(SilexGis.WhiteboxService.WhiteboxServiceHost).Assembly,
        ];

        var named = Types.InAssemblies(ours).ShouldNot().HaveDependencyOnAny(objectModel).GetResult();
        named.IsSuccessful.ShouldBeTrue(FailureMessage(named));

        // Untrusted text is parsed in the pipeline-file library and nowhere else: no other assembly
        // of ours references the package at all.
        var elsewhere = ours
            .Where(a => a != typeof(PipelineFileValidator).Assembly)
            .Where(a => a.GetReferencedAssemblies().Any(r => r.Name == YamlPackage))
            .Select(a => a.GetName().Name)
            .ToArray();
        elsewhere.ShouldBeEmpty("Assemblies other than the pipeline-file library reference the YAML package: " + string.Join(", ", elsewhere));

        // The compiled references leave out a package nothing calls yet, so the build's dependency
        // manifest is read as well: it lists what each project declares, used or not.
        var declaring = ProjectsDeclaringPackage(YamlPackage);
        declaring.ShouldContain(
            PipelineFilesProject,
            "The pipeline-file library no longer declares the YAML package; this rule should be re-read before it is trusted.");
        declaring.Where(p => p.StartsWith("SilexGis.", StringComparison.Ordinal) && p != PipelineFilesProject)
            .ShouldBeEmpty("Only the pipeline-file library may declare the YAML package.");
    }

    private const string YamlPackage = "YamlDotNet";

    /// <summary>The projects in this test's dependency manifest that declare <paramref name="package"/> themselves.</summary>
    private static HashSet<string> ProjectsDeclaringPackage(string package)
    {
        var manifest = Path.Combine(
            AppContext.BaseDirectory,
            typeof(DependencyRuleTests).Assembly.GetName().Name + ".deps.json");
        File.Exists(manifest).ShouldBeTrue($"No dependency manifest at {manifest}.");

        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifest));
        var declaring = new HashSet<string>(StringComparer.Ordinal);
        foreach (var target in document.RootElement.GetProperty("targets").EnumerateObject())
        {
            foreach (var library in target.Value.EnumerateObject())
            {
                if (library.Value.TryGetProperty("dependencies", out var dependencies)
                    && dependencies.EnumerateObject().Any(d => d.Name == package))
                {
                    declaring.Add(library.Name.Split('/')[0]);
                }
            }
        }

        return declaring;
    }

    /// <summary>The survey library's model records and readers, which the application does use.</summary>
    private const string SurveyModelModule = "Therion.Cave3D";

    /// <summary>The survey library's assembly that finds Blender and starts it.</summary>
    private const string BlenderExecutionModule = "Therion.Blender.Execution";

    /// <summary>
    /// The survey-library assemblies the given assemblies reference, followed transitively through
    /// each survey-library assembly's own references, read from the files next to this test without
    /// loading them.
    /// </summary>
    private static HashSet<string> TherionAssembliesReachedFrom(params Assembly[] roots)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>();

        foreach (var root in roots)
        {
            foreach (var name in root.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty))
            {
                if (IsTherionName(name) && reached.Add(name))
                {
                    pending.Enqueue(name);
                }
            }
        }

        while (pending.TryDequeue(out var current))
        {
            var path = Path.Combine(AppContext.BaseDirectory, current + ".dll");
            File.Exists(path).ShouldBeTrue($"{current} is referenced but not in the build output at {path}.");

            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream);
            var metadata = pe.GetMetadataReader();
            foreach (var handle in metadata.AssemblyReferences)
            {
                var name = metadata.GetString(metadata.GetAssemblyReference(handle).Name);
                if (IsTherionName(name) && reached.Add(name))
                {
                    pending.Enqueue(name);
                }
            }
        }

        return reached;
    }

    /// <summary>
    /// The names of the projects this test's build pulled in, read from its dependency manifest:
    /// every SilexGIS project it references and everything those reference in turn.
    /// </summary>
    private static HashSet<string> ProjectsInBuildManifest()
    {
        var manifest = Path.Combine(
            AppContext.BaseDirectory,
            typeof(DependencyRuleTests).Assembly.GetName().Name + ".deps.json");
        File.Exists(manifest).ShouldBeTrue($"No dependency manifest at {manifest}.");

        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifest));
        return document.RootElement.GetProperty("libraries").EnumerateObject()
            .Where(library => library.Value.GetProperty("type").GetString() == "project")
            .Select(library => library.Name.Split('/')[0])
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Every Therion type SilexGIS is allowed to name: the survey readers, the shapes they hand
    /// back, and the parser for what a compilation printed.
    /// </summary>
    /// <remarks>
    /// Nothing here starts anything but the two compiler types in the last group, which the rule
    /// after this list confines to one class. The rest are file readers, immutable records
    /// describing a cave, the centreline graph types derived from them, and a log parser that reads
    /// text. The list is expected to grow when the application reads more of the survey format,
    /// and each addition is somebody deciding that the type is a reader — which is exactly the
    /// review this rule exists to force.
    /// </remarks>
    private static readonly HashSet<string> AllowedTherionTypes = new(StringComparer.Ordinal)
    {
        // The parsed cave model and the shapes hanging off it.
        "Therion.Cave3D.CaveLrud",
        "Therion.Cave3D.CaveModel",
        "Therion.Cave3D.CavePassage",
        "Therion.Cave3D.CavePassageStation",
        "Therion.Cave3D.CaveShot",
        "Therion.Cave3D.CaveShotFlags",
        "Therion.Cave3D.CaveShotSection",
        "Therion.Cave3D.CaveStation",
        "Therion.Cave3D.CaveStationFlags",
        "Therion.Cave3D.CaveSurvey",
        "Therion.Cave3D.CaveVector3",

        // The rest of what hangs off a parsed model, reachable since the reading began marking a
        // file's wall shots for itself: that produces a model with the legs changed and everything
        // else carried across unaltered, so the copy names every one of the model's own types.
        // Looked at one at a time, which is what this rule is for — four immutable records
        // describing wall meshes, a terrain height grid, its texture and a loop-closure error, and
        // an enum naming which of the two formats a model was read from. Not one of them reads a
        // file, locates anything or starts anything; they are shapes a reader hands back.
        "Therion.Cave3D.CaveScrap",
        "Therion.Cave3D.CaveSourceFormat",
        "Therion.Cave3D.CaveSurfaceBitmap",
        "Therion.Cave3D.CaveSurfaceGrid",
        "Therion.Cave3D.CaveTraverseError",

        // One face of a wall surface the compiler modelled: three positions in the point list of
        // the record above, and nothing else. Reached since those surfaces are drawn as walls, and
        // a value with three numbers in it is as far from starting a process as a type can be.
        "Therion.Cave3D.CaveTriangle",

        // The centreline graph derived from a model.
        "Therion.CaveGeometry.CenterlineBranch",
        "Therion.CaveGeometry.CenterlineComponent",
        "Therion.CaveGeometry.CenterlineEdgeGeometry",
        "Therion.CaveGeometry.CenterlineGraph",
        "Therion.CaveGeometry.CenterlineReducedGraph",

        // A flyby handed over as a render bundle: a zip somebody unpacks and renders with Blender
        // on a machine of their own. Everything below is the half of the library's Blender code
        // that writes data, read type by type when the first of them was used; the half that finds
        // a Blender and starts it is another assembly, which the rule after this one keeps out of
        // the build whatever this list says.
        //
        // A mesh as the library's writer takes one, and the writer: vertices and triangles in,
        // the bytes of a binary PLY file out. And a box of two corners.
        "Therion.CaveGeometry.BoundingBox",
        "Therion.CaveGeometry.CaveMesh",
        "Therion.CaveGeometry.Writers.PlyWriter",

        // The order a cave appears in: the library measures the distance along the passages from
        // the entrances over a model's legs (shortest paths over a graph in memory) and gives each
        // vertex of a wall the number of the nearest place on the centreline (a search tree in
        // memory). A model in, numbers out; nothing is read and nothing is started.
        // A plain graph of legs — two station names, two places and, optionally, the day it was
        // surveyed — handed to the same measuring; a date is a number of years, nothing more.
        "Therion.CaveGeometry.RevealField",
        "Therion.CaveGeometry.RevealGraphLeg",
        "Therion.CaveGeometry.RevealLeg",
        "Therion.CaveGeometry.RevealOptions",
        "Therion.CaveGeometry.RevealSource",

        // The days one file of a survey gives its legs, looked up for the legs of another file of
        // the same survey by where their two ends are: a dictionary of rounded positions in
        // memory, built from a parsed model. A model in, days out; nothing is read or started.
        "Therion.CaveGeometry.SurveyLegDates",

        // The scene plan — the description of one render that the bundle carries as JSON — in the
        // records and enums it is made of: the frame, the clock, a model and its turn, the camera
        // and each of its poses with the pose's own orientation, the look with its materials,
        // lights and background, what is written over the picture, and where the render writes.
        // Immutable values every one; the quaternion and the validator's error carry arithmetic
        // and a sentence, and nothing else here carries any behaviour at all.
        "Therion.Blender.ColorRgb",
        "Therion.Blender.SpecError",
        "Therion.Blender.Plan.PlanCamera",
        "Therion.Blender.Plan.PlanCameraKey",
        "Therion.Blender.Plan.PlanColorStop",
        "Therion.Blender.Plan.PlanContainer",
        "Therion.Blender.Plan.PlanCounterUnit",
        "Therion.Blender.Plan.PlanEngine",
        "Therion.Blender.Plan.PlanFrame",
        "Therion.Blender.Plan.PlanInterpolation",
        "Therion.Blender.Plan.PlanLight",
        "Therion.Blender.Plan.PlanLightKind",
        "Therion.Blender.Plan.PlanLook",
        "Therion.Blender.Plan.PlanMaterial",
        "Therion.Blender.Plan.PlanMaterialKind",
        "Therion.Blender.Plan.PlanModel",
        "Therion.Blender.Plan.PlanOutput",
        "Therion.Blender.Plan.PlanOutputKind",
        "Therion.Blender.Plan.PlanQuaternion",
        "Therion.Blender.Plan.PlanRotation",
        "Therion.Blender.Plan.PlanScreenItem",
        "Therion.Blender.Plan.PlanScreenTexts",
        "Therion.Blender.Plan.PlanTimeline",
        "Therion.Blender.Plan.PlanWorld",
        "Therion.Blender.Plan.PlanWorldKind",
        "Therion.Blender.Plan.ScenePlan",

        // What changes while the clip runs, in the plan's own records: a change names its target
        // and gives each property its keys — shown or hidden, how much of it is there, a colour
        // laid over it, a model's stretch, a light's strength, the world's colour and strength —
        // each a time, a value and the word for how the value is reached, and for a colour the
        // word for how it is mixed on the way. Immutable values and two enums; the player keys
        // them in Blender, on the reader's machine, and nothing of that runs here.
        "Therion.Blender.Plan.PlanChange",
        "Therion.Blender.Plan.PlanChangeTarget",
        "Therion.Blender.Plan.PlanColorKey",
        "Therion.Blender.Plan.PlanColorMix",
        "Therion.Blender.Plan.PlanEasing",
        "Therion.Blender.Plan.PlanNumberKey",
        "Therion.Blender.Plan.PlanTintKey",
        "Therion.Blender.Plan.PlanVectorKey",
        "Therion.Blender.Plan.PlanVisibleKey",

        // Where a ramp of colours over height measures its heights — in the scene, or in the
        // model's own mesh: one enum with two values.
        "Therion.Blender.Plan.PlanRampSpace",

        // What a plan points out — a marker, a name with a line to what it names, a picture at a
        // point of a model — and how a model appears part by part: records and an enum, read by
        // the validator and written out by the serializer. A picture is named by a path inside the
        // bundle, which this application fills from bytes it holds; no record opens anything.
        "Therion.Blender.Plan.PlanAnnotation",
        "Therion.Blender.Plan.PlanAnnotationKind",
        "Therion.Blender.Plan.PlanPhotoFrame",
        "Therion.Blender.Plan.PlanRevealFront",
        "Therion.Blender.Plan.PlanRevealGlow",

        // From spans of a clip to the keys that show a thing in them: a span is two numbers, and
        // the one method called (`Shown`) is arithmetic on frames. Read to its last line for this
        // entry: the planner's other methods lower a scene description and spell file names, and
        // none of it opens a file either — this application calls none of those.
        "Therion.Blender.Plan.AnnotationPlanner",
        "Therion.Blender.Plan.PlanWindow",

        // The lamp on the camera turned up by distances it is given: arithmetic on numbers and on
        // a plan's records — an energy by the square of a distance, the keys a straight line
        // between their neighbours stands in for left out — returning a plan with those keys
        // on its lamp. Read to its last line: it opens nothing and starts nothing.
        "Therion.Blender.Plan.LampReach",

        // The rule for a reveal's keys — its first and its last, the edge and the glow — and the
        // text item that counts the year a reveal by date has got to: both arithmetic on the
        // numbers given, returning plan records. Read to its last line for this entry: the one
        // method that opens a file (`GeometryFor`, which reads a survey file named in a scene
        // description for its dates) is not called here, and nothing in the type starts anything.
        "Therion.Blender.Plan.RevealPlanner",

        // How soft the edge of a reveal is and what colour it glows in, as the library's own
        // defaults: a record made with `new` and read, so the numbers stay the library's.
        "Therion.Blender.RevealSpec",

        // What works on a plan: the validator (a plan in, a list of what is wrong with it out),
        // the serializer (a plan in, JSON text out) and the builder, asked for the draft copy of a
        // plan, for the library's own rock and lights as plan records, for the list of player
        // modules a plan's sections need, and to put laid-out texts into a plan. All three compute
        // and return; none opens a file.
        "Therion.Blender.Plan.ScenePlanBuilder",
        "Therion.Blender.Plan.ScenePlanSerializer",
        "Therion.Blender.Plan.ScenePlanValidator",

        // The library's layout of the texts over a picture — where a title, a caption, a corner
        // line and a north arrow stand and how large they are — asked with a plan that is there
        // already, and what it is asked to lay out: the records for overlays, captions and an end
        // card. And the two settings its rock and its lights are asked by, each a record with one
        // enum. Plain records and enums, and functions from records to records.
        "Therion.Blender.Plan.ScreenTextPlanner",
        "Therion.Blender.Subtitles",
        "Therion.Blender.CaptionSpec",
        "Therion.Blender.EndCardSpec",
        "Therion.Blender.LightingRig",
        "Therion.Blender.LightingSpec",
        "Therion.Blender.MaterialsSpec",
        "Therion.Blender.OverlaySpec",
        "Therion.Blender.RockMaterial",

        // The bundle writer and what it is handed. It writes one zip into a stream it is given: the
        // plan, each mesh from the stream that this application opens over the bytes it has just
        // made — no file is named and none is read —, two run scripts, a licence, a notice, the
        // notes with the sections this application adds to them, and the player — Python the
        // library carries as text and never runs. Read to its last line for this entry: it writes
        // to the one stream and starts nothing; rendering is for whoever unpacks the zip.
        "Therion.Blender.Player.RenderBundleContent",
        "Therion.Blender.Player.RenderBundleReadmeSection",
        "Therion.Blender.Player.RenderBundleWriter",

        // The render node protocol: the messages a render worker on the operator's own machine and
        // this server exchange, as records, with the library's JSON for them, its schema (text
        // embedded in the assembly), its receiver check of a message against that schema (a JSON
        // document walked in memory) and the rules both ends keep — which names a job and a result
        // file may have, what a SHA-256 looks like, which failures are passing. Read to its last
        // line for this entry: records, a serializer, regular expressions and arithmetic on
        // numbers. Nothing in it opens a connection, a file or a process; the worker that does all
        // three is in the module the rule after this one keeps out of the build.
        "Therion.Blender.RenderNodeBundle",
        "Therion.Blender.RenderNodeClaim",
        "Therion.Blender.RenderNodeComplete",
        "Therion.Blender.RenderNodeFail",
        "Therion.Blender.RenderNodeFailure",
        "Therion.Blender.RenderNodeFile",
        "Therion.Blender.RenderNodeHeartbeat",
        "Therion.Blender.RenderNodeHeartbeatReply",
        "Therion.Blender.RenderNodeJob",
        "Therion.Blender.RenderNodeLimits",
        "Therion.Blender.RenderNodeProtocol",

        // Whether a name is the same file on every system — not a device name of Windows, no
        // character Windows refuses, no trailing dot or space — asked of a bundle's base name made
        // here; and text from elsewhere made fit to print. Read to its last line for this entry:
        // comparisons over the characters of a string, and a string builder. It opens nothing.
        "Therion.Blender.PortableNames",

        // Reading a survey file, and the refusal when it is not one.
        "Therion.Cave3D.Parsing.CaveFileFormatException",
        "Therion.Cave3D.Parsing.CaveModelReader",

        // Writing an invented survey in the compiled Therion format for the development data: a
        // model in, bytes in memory out. It reads nothing, locates nothing and starts nothing.
        "Therion.Cave3D.Parsing.LoxWriter",

        // The orientation statistics, which the domain reaches (and only the domain should need):
        // azimuth folding, the plane and line records with the pole of a plane, the equal-area
        // net's projection and its point, Kamb's density and its grid, and Watson's U² with its
        // result. Pure arithmetic over numbers in a module that references nothing but the base
        // class library — it reads no file, locates nothing and starts nothing.
        "Therion.Orientation.AxialMean",
        "Therion.Orientation.AxialStatistics",
        "Therion.Orientation.Azimuth",
        "Therion.Orientation.EqualAreaNet",
        "Therion.Orientation.KambDensity",
        "Therion.Orientation.KambDensityGrid",
        "Therion.Orientation.LineOrientation",
        "Therion.Orientation.NetPoint",
        "Therion.Orientation.PlaneOrientation",
        "Therion.Orientation.Planes",
        "Therion.Orientation.WatsonU2",
        "Therion.Orientation.WatsonU2Result",

        // Reading what a compilation printed. Text in, records out — this starts no compiler.
        "Therion.Build.TherionLogDeclination",
        "Therion.Build.TherionLogDiagnostic",
        "Therion.Build.TherionLogLoopError",
        "Therion.Build.TherionLogOutcome",
        "Therion.Build.TherionLogParser",
        "Therion.Build.TherionLogRange",
        "Therion.Build.TherionLogSummary",

        // The one type here that starts a process — the Therion compiler, run over a project
        // built around an uploaded survey — and the options record whose last-say hook over the
        // process start is where the sandbox is applied. Listed so that the assembly may name
        // them at all; where in the assembly is the next rule's business.
        "Therion.Build.TherionCompileOptions",
        "Therion.Build.TherionCompiler",

        // What naming that compiler at all names with it, because its constructor and its compile
        // method are written in these types: the record it returns, the line it reports while it
        // runs, the interface through which the caller says where the Therion binary is and the
        // record it says it with, and the two interfaces for the compiler's own output parser and
        // artefact collector, whose defaults it builds itself. Three records and three interfaces;
        // none of them starts or locates anything. The library's own implementation of the locator
        // interface does both — it searches the host for executables and runs them to read their
        // versions — and stays off this list: the caller answers with the one path it was
        // configured with.
        "Therion.Build.IOutputArtifactCollector",
        "Therion.Build.ITherionOutputParser",
        "Therion.Processing.Abstractions.CompileResult",
        "Therion.Processing.Abstractions.CompilerOutputLine",
        "Therion.Processing.Abstractions.IExternalToolLocator",
        "Therion.Processing.Abstractions.ToolInfo",

        // The record the artefact collector interface answers in, named by the collector the
        // runner hands the compiler in place of the library's own, which walks the project and
        // follows links into folders: the runner's answers with an empty list. A record of a
        // path, a kind, a size and a time; it reads and starts nothing.
        "Therion.Processing.Abstractions.OutputArtifact",

        // Judging a compile by its log: the record of one file the log says was written, and the
        // comparison of those with the files the configuration asked for. Text in, lists out.
        "Therion.Build.OutputReconciler",
        "Therion.Build.OutputReconciliation",
        "Therion.Build.TherionLogOutputFile",

        // The project scaffold for a survey a field device uploaded: the reader of the survey
        // file's header, the options and plan records, the planner that turns them into the text
        // of a configuration and a wrapper survey, and the named catalogue of outputs. The planner
        // writes no file and starts nothing — the caller writes what it planned.
        "Therion.Workspace.Import.ExportItem",
        "Therion.Workspace.Import.ScaffoldExpectedOutput",
        "Therion.Workspace.Import.ScaffoldExportPresets",
        "Therion.Workspace.Import.ScaffoldFile",
        "Therion.Workspace.Import.ScaffoldOptions",
        "Therion.Workspace.Import.ScaffoldPlan",
        "Therion.Workspace.Import.ScaffoldSourceCopy",
        "Therion.Workspace.Import.TopodroidProjectScaffold",
        "Therion.Workspace.Import.TopodroidSurveyHeader",
        "Therion.Workspace.Import.TopodroidSurveyHeaderReader",

        // Reading a project's source files, to join a survey to it. The tokenizer and the two parsers:
        // text in, a syntax tree of immutable records out, and where in the text each of them stands.
        // They open no file and start nothing. They do go one call deeper with every block, and a
        // stack that runs out ends the process, so no file reaches them but through the one reader
        // that has counted its blocks first, by the tokenizer and in a loop.
        "Therion.Core.SourceLocation",
        "Therion.Core.SourceSpan",
        "Therion.Syntax.ParseResult`1",
        "Therion.Syntax.ParserOptions",
        "Therion.Syntax.ThconfigParser",
        "Therion.Syntax.TherionToken",
        "Therion.Syntax.TherionTokenKind",
        "Therion.Syntax.TherionTokenizer",
        "Therion.Syntax.ThParser",

        // The records of that tree a join reads: the surveys, groups, centrelines and surfaces with what
        // is in them, the lines that bring files in, tie stations, fix them or name a coordinate
        // system or a declination, the maps with their members, and a line no parser knows.
        "Therion.Syntax.BlockCommand",
        "Therion.Syntax.CentrelineCommand",
        "Therion.Syntax.CsCommand",
        "Therion.Syntax.DataRow",
        "Therion.Syntax.DeclinationCommand",
        "Therion.Syntax.EquateCommand",
        "Therion.Syntax.GroupCommand",
        "Therion.Syntax.InputCommand",
        "Therion.Syntax.MapCommand",
        "Therion.Syntax.MapMemberRef",
        "Therion.Syntax.StationFix",
        "Therion.Syntax.SurfaceCommand",
        "Therion.Syntax.SurveyCommand",
        "Therion.Syntax.TherionCommand",
        "Therion.Syntax.TherionFile",
        "Therion.Syntax.TherionNode",
        "Therion.Syntax.UnknownCommand",
        "Therion.Syntax.XviFile",

        // Splitting a line into its words and taking quotes off one: functions on a string. And which
        // file a reference means, asked with a function of the caller's that says which files there
        // are: arithmetic on paths, which looks at no disk of its own.
        "Therion.Syntax.SourceGraph",
        "Therion.Syntax.TherionStrings",

        // The files of a project, given here as bytes in memory, and the reading of them all into
        // surveys, shots, ties and fixed points under their full names: records out. The scan over
        // two such readings that says whether one tells a position the other does not. The first of
        // them can also walk a folder, which is not asked of it here; nothing is written or started,
        // and the half of that namespace that runs git is not named.
        "Therion.Workspace.History.ProjectFiles",
        "Therion.Workspace.History.SensitiveDataScan",
        "Therion.Workspace.History.SensitiveScan",
        "Therion.Workspace.History.SnapshotEquate",
        "Therion.Workspace.History.SnapshotFix",
        "Therion.Workspace.History.SnapshotProblem",
        "Therion.Workspace.History.SnapshotProblemKind",
        "Therion.Workspace.History.SnapshotShot",
        "Therion.Workspace.History.SnapshotSurvey",
        "Therion.Workspace.History.SurveySnapshot",
        "Therion.Workspace.History.SurveySnapshotReader",

        // The same reading of a project with every file asked for of a function of the caller's when it
        // is opened, which is what counts the openings and can end them. The one member of the source
        // that reads a disk is used only when no function is given; one always is.
        "Therion.Workspace.Flatten.FlattenFileSource",
        "Therion.Workspace.Flatten.FlattenOptions",
        "Therion.Workspace.Flatten.FlattenResult",
        "Therion.Workspace.Flatten.SurveyFlattener",

        // A survey file as text with its encoding, back to the bytes it came from: called with bytes in
        // memory both ways, and refusing a letter the encoding cannot hold. Beside it the edits to
        // such texts — a place, what stood there, what will — applied to a string, and the check that
        // a set of them fits its files, asked with functions of the caller's. The class that writes a
        // set of edits to disk is not named here: this application writes only copies of its own.
        "Therion.Workspace.Editing.EditBatch",
        "Therion.Workspace.Editing.EditBatchCheck",
        "Therion.Workspace.Editing.EditBatchChecker",
        "Therion.Workspace.Editing.FileCopy",
        "Therion.Workspace.Editing.FileCreate",
        "Therion.Workspace.Editing.FileTextEdits",
        "Therion.Workspace.Editing.MapEditProblem",
        "Therion.Workspace.Editing.MapMemberEdits",
        "Therion.Workspace.Editing.MapMemberPlan",
        "Therion.Workspace.Editing.SourceFile",
        "Therion.Workspace.Editing.SourceFileIo",
        "Therion.Workspace.Editing.TextEdit",
        "Therion.Workspace.Editing.TextFileFormat",
        "Therion.Workspace.Editing.TextSplicer",
        "Therion.Workspace.Editing.UndecodableBytesException",
        "Therion.Workspace.Editing.UnrepresentableCharacterException",

        // The planner of the lines that join a survey to a project: the request and what it is told of
        // the project in, a list of text edits out. It asks for its files through functions it is
        // given, follows links only within the folder it is told of, which here holds nothing, and
        // writes no file. With it the names it speaks in, and the model of a workspace its context
        // holds, built here over nothing at all.
        "Therion.Semantics.Linking.FileScopes",
        "Therion.Semantics.Linking.SurveyScopeResolver",
        "Therion.Semantics.QualifiedName",
        "Therion.Semantics.SemanticModel",
        "Therion.Semantics.WorkspaceSemanticModel",
        "Therion.Workspace.Linking.LinkContext",
        "Therion.Workspace.Linking.LinkCopy",
        "Therion.Workspace.Linking.LinkDestination",
        "Therion.Workspace.Linking.LinkMember",
        "Therion.Workspace.Linking.LinkOptions",
        "Therion.Workspace.Linking.LinkPlan",
        "Therion.Workspace.Linking.LinkRequest",
        "Therion.Workspace.Linking.LinkSide",
        "Therion.Workspace.Linking.LinkWarning",
        "Therion.Workspace.Linking.LinkWarningCode",
        "Therion.Workspace.Linking.SourceSurvey",
        "Therion.Workspace.Linking.SurveyLinkPlanner",
    };

    /// <summary>
    /// The survey library types that start the Therion compiler, or that hand the caller the
    /// process just before it starts.
    /// </summary>
    private static readonly string[] CompilerStartingTherionTypes =
    [
        "Therion.Build.TherionCompileOptions",
        "Therion.Build.TherionCompiler",
    ];

    /// <summary>The namespace of the one class allowed to name <see cref="CompilerStartingTherionTypes"/>.</summary>
    private const string SandboxedRunnerNamespace = "SilexGis.Infrastructure.Surveys";

    /// <summary>The name of the one class allowed to name <see cref="CompilerStartingTherionTypes"/>.</summary>
    private const string SandboxedRunnerName = "SandboxedTherionRunner";

    [Fact]
    public void Only_the_sandboxed_runner_names_the_survey_library_code_that_starts_the_compiler()
    {
        // The compiler runs over files a field device uploaded, so starting it is starting a
        // program on the server with somebody else's input. What makes that acceptable is the
        // wrapper the start goes through — no network, a filesystem limited to the run's own
        // directory, limits on time, memory and processes — and a wrapper is only a guarantee if
        // nothing can start the compiler without it. So exactly one class may name the types that
        // start it: the one that applies the wrapper. A second caller anywhere, however
        // well-meant, would be a path to the compiler that the sandbox does not stand on.
        //
        // The class is matched by name and namespace together, so a namesake elsewhere is no way
        // round it. Its compiler-generated members (the state machine of an async method, the
        // closure of a lambda) are checked as part of it by the rule library, which is what lets
        // a name match cover them.
        foreach (var assembly in new[]
                 {
                     typeof(Visibility).Assembly,
                     typeof(InfrastructureMarker).Assembly,
                     typeof(Program).Assembly,
                     // The compiler service compiles through the same runner, and is held to the
                     // same rules as the application: it names no Therion type of its own.
                     typeof(SilexGis.TherionService.TherionServiceHost).Assembly,
                     // So is the analysis service, which shares the infrastructure layer.
                     typeof(SilexGis.WhiteboxService.WhiteboxServiceHost).Assembly,
                     // And the pipeline file's reader and validator, which infrastructure references,
                     // and the command-line checker built from them.
                     typeof(PipelineFileValidator).Assembly,
                     typeof(LintProgram).Assembly,
                 })
        {
            var result = Types.InAssembly(assembly)
                .That()
                .DoNotHaveName(SandboxedRunnerName)
                .Or()
                .DoNotResideInNamespace(SandboxedRunnerNamespace)
                .ShouldNot()
                .HaveDependencyOnAny(CompilerStartingTherionTypes)
                .GetResult();

            result.IsSuccessful.ShouldBeTrue(
                $"{assembly.GetName().Name}: only {SandboxedRunnerNamespace}.{SandboxedRunnerName} "
                + "may start the survey compiler. " + FailureMessage(result));
        }
    }

    /// <summary>
    /// The Therion types an assembly names, read out of its type-reference table.
    /// </summary>
    /// <remarks>
    /// This reads the compiled file rather than loading types reflectively: a type reference is
    /// recorded whether or not the referencing code ever runs, and resolving it through reflection
    /// would need the referenced assembly to load, which is the thing being kept at arm's length.
    /// </remarks>
    private static HashSet<string> TherionTypesReferencedBy(Assembly assembly)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        using var stream = File.OpenRead(assembly.Location);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();

        foreach (var handle in metadata.TypeReferences)
        {
            var reference = metadata.GetTypeReference(handle);
            var space = metadata.GetString(reference.Namespace);
            var name = metadata.GetString(reference.Name);
            var full = string.IsNullOrEmpty(space) ? name : $"{space}.{name}";

            // "Therion" alone would also match a hypothetical "TherionSomething" assembly of our
            // own, so the boundary is the dot.
            if (full is "Therion" || full.StartsWith("Therion.", StringComparison.Ordinal))
            {
                names.Add(full);
            }
        }

        return names;
    }

    [Fact]
    public void Deciding_who_may_read_a_row_never_asks_what_state_it_is_in()
    {
        // Where an activity has got to and who may read it are two questions, and only one of
        // them is a permission. A draft is not a security boundary: a trip or a camp marked
        // public is public while it is still being written, and one marked private stays shut
        // after it is announced — visibility and the access entries answer readability on their
        // own. The moment a second rule could answer it, the two are free to disagree, and the
        // disagreement would be a disclosure rather than a bug somebody notices.
        //
        // So the lifecycle vocabulary may not be reachable from the code that decides access at
        // all — not the evaluator, not its query twin, not the ruleset that feeds them. This
        // makes a reference somebody adds fail the build rather than review.
        //
        // How settled a trip's preparation is answers to the same rule and is named here for the
        // same reason. It is a reading of rows, not a state, and it must never become a second
        // thing deciding who sees a plan: a trip whose party has ticked nothing is exactly as
        // visible as one that has ticked everything, to exactly the same people.
        var domain = Types.InAssembly(typeof(Visibility).Assembly)
            .That()
            .ResideInNamespaceStartingWith("SilexGis.Domain.Access")
            .Or()
            .ResideInNamespaceStartingWith("SilexGis.Domain.Permissions")
            .ShouldNot()
            .HaveDependencyOnAny(StateVocabulary)
            .GetResult();

        domain.IsSuccessful.ShouldBeTrue(FailureMessage(domain));

        var infrastructure = Types.InAssembly(typeof(InfrastructureMarker).Assembly)
            .That()
            .ResideInNamespaceStartingWith("SilexGis.Infrastructure.Permissions")
            .ShouldNot()
            .HaveDependencyOnAny(StateVocabulary)
            .GetResult();

        infrastructure.IsSuccessful.ShouldBeTrue(FailureMessage(infrastructure));
    }

    /// <summary>
    /// Every way of naming a neighbouring photo library, so that a rule about "reaching one" cannot
    /// be walked around by naming the product instead of the contract.
    /// </summary>
    private static readonly string[] PhotoLibraryTypes =
    [
        "SilexGis.Infrastructure.PhotoLibraries.IPhotoLibrary",
        "SilexGis.Infrastructure.PhotoLibraries.ImmichClient",
        "SilexGis.Infrastructure.PhotoLibraries.PhotoPrismClient",
    ];

    [Fact]
    public void Only_the_photo_library_slice_reaches_a_photo_library_at_all()
    {
        // Whether this installation is talking to a photo library is one decision, and it is taken
        // in one slice. A route somewhere else that resolved a library for itself would be outside
        // every surface that knows the decision exists, and the failure is silent: requests keep
        // going to a library somebody stopped, which looks exactly like a library that is working,
        // and the only symptom is traffic at a neighbour's container that nobody is watching.
        //
        // Both the shared contract and the two products are named, because a handler that asks for
        // a product by name reaches a library exactly as completely as one that asks for the
        // contract, and both are resolvable.
        var result = Types.InAssembly(typeof(Program).Assembly)
            .That()
            .DoNotResideInNamespaceStartingWith("SilexGis.Api.Features.PhotoLibraries")
            .ShouldNot()
            .HaveDependencyOnAny(PhotoLibraryTypes)
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(FailureMessage(result));
    }

    [Fact]
    public void Nothing_reaches_a_neighbouring_photo_library_without_asking_whether_it_may()
    {
        // Inside the slice, a type that can reach a library must also hold the object that decides
        // whether it may, so that a new route which forgets fails the build rather than review.
        //
        // What this rule can and cannot see is worth stating, because it is easy to read it as more
        // than it is. It constrains types, not methods: it proves that a class reaching a library
        // also names the gate, and cannot prove that every handler inside that class went through
        // it. That gap is closed underneath rather than here — each client asks the same question
        // for itself in the one method its outgoing calls already go through, so a handler added to
        // an existing class and never given the gate is refused by the library client instead of
        // quietly succeeding. This rule is the earlier and louder of the two signals, not the only
        // one.
        const string gate = "SilexGis.Api.Features.PhotoLibraries.PhotoLibraryGate";

        var reachers = Types.InAssembly(typeof(Program).Assembly)
            .That()
            .ResideInNamespaceStartingWith("SilexGis.Api.Features.PhotoLibraries")
            .And()
            .DoNotHaveName(nameof(PhotoLibraryGate))
            .And()
            .HaveDependencyOnAny(PhotoLibraryTypes);

        // Asserted before the rule, because a rule over an empty set passes: a renamed namespace or
        // a slice that stopped naming the contract would otherwise turn this into a test that
        // proves nothing while staying green.
        reachers.GetTypes().ShouldNotBeEmpty(
            "No type in the photo-library slice reaches a library any more — check this rule still "
            + "describes the code before trusting it.");

        var result = reachers.Should().HaveDependencyOn(gate).GetResult();

        result.IsSuccessful.ShouldBeTrue(FailureMessage(result));
    }

    /// <summary>
    /// What a row is in the middle of, and how far through its preparation it is. Neither is an
    /// answer to who may read it, and neither may be reachable from the code that decides that.
    /// </summary>
    private static readonly string[] StateVocabulary =
    [
        "SilexGis.Domain.Entities.ActivityState",
        "SilexGis.Domain.Entities.TripChecklistTick",
        "SilexGis.Domain.Trips.TripReadiness",
    ];

    private static string FailureMessage(NetArchTest.Rules.TestResult result) =>
        result.IsSuccessful
            ? string.Empty
            : $"Violating types: {string.Join(", ", result.FailingTypeNames ?? Enumerable.Empty<string>())}";
}
