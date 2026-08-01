namespace Atom;

[BuildDefinition]
[GenerateEntryPoint]
[GenerateSolutionModel]
internal interface IBuild : IWorkflowBuildDefinition,
    IGithubWorkflows,
    ICheckPrForBreakingChanges,
    INugetPackageUnlistHelper,
    IApproveDependabotPr,
    IGitVersion,
    IDotnetPublishHelper,
    IDotnetTestHelper,
    INugetHelper,
    IGithubReleaseHelper,
    IDocFxHelper,
    IWaitForCopilotReview,
    IPlaywrightHelper
{
    private static readonly string[] TestProjects =
    [
        Projects.Cleanarr_Application_Tests.Name,
        Projects.Cleanarr_Domain_Tests.Name,
        Projects.Cleanarr_E2E_Tests.Name,
        Projects.Cleanarr_E2EHost_Tests.Name,
        Projects.Cleanarr_Integrations_Tests.Name,
        Projects.Cleanarr_Persistence_Tests.Name,
    ];

    static readonly string[] PlatformNames =
    [
        WorkflowLabels.Github.RunsOn.Windows_Latest,
        WorkflowLabels.Github.RunsOn.Windows_11_Arm,
        WorkflowLabels.Github.RunsOn.Ubuntu_Latest,
        WorkflowLabels.Github.RunsOn.Ubuntu_24_04_Arm,
        WorkflowLabels.Github.RunsOn.MacOs_15_Intel,
        WorkflowLabels.Github.RunsOn.MacOs_Latest,
    ];

    [ParamDefinition("nuget-push-feed", "The Nuget feed to push to.")]
    string NugetFeed => GetParam(() => NugetFeed, "https://api.nuget.org/v3/index.json");

    [SecretDefinition("nuget-push-api-key", "The API key to use to push to Nuget.")]
    string NugetApiKey => GetParam(() => NugetApiKey)!;

    [ParamDefinition("docker-image", "The Docker image name to build.")]
    string DockerImageName => GetParam(() => DockerImageName, "cleanarr");

    [ParamDefinition("docker-tag", "The Docker image tag to build.")]
    string DockerImageTag => GetParam(() => DockerImageTag, "latest");

    Target Build =>
        t => t
            .DescribedAs("Packs the projects")
            .ProducesArtifact(Projects.Cleanarr.Name)
            .Executes(async cancellationToken =>
                await DotnetPublishAndStage(Projects.Cleanarr.Name, cancellationToken: cancellationToken));

    Target BuildDocker =>
        t => t
            .DescribedAs("Packages the Docker image")
            .UsesParam(nameof(DockerImageName))
            .UsesParam(nameof(DockerImageTag))
            .ProducesArtifact($"{Projects.Cleanarr.Name}-docker")
            .Executes(async cancellationToken =>
            {
                var project = Projects
                    .Cleanarr
                    .Path(RootedFileSystem)
                    .ToString()
                    .Quoted;

                var artifactDirectory = RootedFileSystem.Path.Combine(RootedFileSystem.CurrentDirectory.Path,
                    "atom-publish",
                    $"{Projects.Cleanarr.Name}-docker");

                RootedFileSystem.Directory.CreateDirectory(artifactDirectory);

                var dockerArchivePath = RootedFileSystem.Path.Combine(artifactDirectory, "cleanarr.tar.gz");

                string[] arguments =
                [
                    $"publish {project}",
                    "--configuration Release",
                    "--os linux",
                    "--arch x64",
                    "/t:PublishContainer",
                    $"-p:ContainerRepository={DockerImageName.Quoted}",
                    $"-p:ContainerImageTag={DockerImageTag.Quoted}",
                    $"-p:ContainerArchiveOutputPath={dockerArchivePath.Quoted}",
                ];

                await ProcessRunner.RunAsync(new("dotnet", arguments)
                    {
                        WorkingDirectory = RootedFileSystem.CurrentDirectory.Path,
                    },
                    cancellationToken);
            });

    Target Test =>
        t => t
            .DescribedAs("Tests the projects")
            .ProducesArtifacts(TestProjects)
            .Executes(async cancellationToken =>
            {
                var exitCode = 0;

                foreach (var project in TestProjects)
                    exitCode += await DotnetTestAndStage(project, cancellationToken: cancellationToken);

                if (exitCode != 0)
                    throw new StepFailedException("One or more unit tests failed");
            });

    Target UiTest =>
        t => t
            .DescribedAs("Runs browser E2E tests headed for interactive inspection")
            .UsesParam(nameof(PlaywrightConfiguration))
            .UsesParam(nameof(PlaywrightScenario))
            .UsesParam(nameof(PlaywrightSlowMoMilliseconds))
            .UsesParam(nameof(PlaywrightInspector))
            .Executes(cancellationToken => RunPlaywrightTest(true, cancellationToken));

    Target UiTestHeadless =>
        t => t
            .DescribedAs("Runs the browser E2E suite headlessly")
            .UsesParam(nameof(PlaywrightConfiguration))
            .UsesParam(nameof(PlaywrightScenario))
            .Executes(cancellationToken => RunPlaywrightTest(false, cancellationToken));

    Target PushToRelease =>
        d => d
            .DescribedAs("Pushes the packages to the release feed.")
            .RequiresParam(nameof(GithubToken))
            .ConsumesVariable(nameof(SetupBuildInfo), nameof(BuildVersion))
            .ConsumesVariable(nameof(SetupBuildInfo), nameof(BuildId))
            .ConsumesArtifact(nameof(Build), Projects.Cleanarr.Name)
            .ConsumesArtifacts(nameof(Test), TestProjects)
            .DependsOn(nameof(UiTest))
            .DependsOn(nameof(UiTestHeadless))
            .Executes(async () =>
            {
                await UploadArtifactToRelease(Projects.Cleanarr.Name, $"v{BuildVersion}");

                foreach (var project in TestProjects)
                    await UploadArtifactToRelease(project, $"v{BuildVersion}");
            });

    Target BuildDocs =>
        t => t
            .DescribedAs("Builds the DocFX documentation.")
            .ProducesArtifact(GeneratedDocsArtifactName)
            .Executes(cancellationToken => BuildDocFxDocs(cancellationToken: cancellationToken));

    Target ServeDocs =>
        t => t
            .DescribedAs("Serves the DocFX documentation.")
            .DependsOn(nameof(BuildDocs))
            .Executes(ServeDocFxDocs);

    Target PublishDocs =>
        t => t
            .DescribedAs("Publishes the DocFX documentation to Github Pages.")
            .RequiresParam(nameof(GithubToken))
            .ConsumesArtifact(nameof(BuildDocs), GeneratedDocsArtifactName)
            .DependsOn(nameof(SetupBuildInfo))
            .Executes(cancellationToken =>
                PublishDocFxDocsToGithub(GithubToken, GeneratedDocsArtifactName, cancellationToken));

    IReadOnlyList<IBuildOption> IBuildDefinition.Options =>
    [
        BuildOptions.GitVersion.ProvideBuildId,
        BuildOptions.GitVersion.ProvideBuildVersion,
        BuildOptions.Steps.SetupDotnet.Dotnet100X(),
    ];

    IReadOnlyList<WorkflowDefinition> IWorkflowBuildDefinition.Workflows =>
    [
        new("Validate")
        {
            Triggers = [WorkflowTriggers.Manual, WorkflowTriggers.PullIntoMain],
            Targets =
            [
                new(nameof(SetupBuildInfo)),
                new(nameof(Build))
                {
                    MatrixDimensions =
                    [
                        new(nameof(JobRunsOn))
                        {
                            Values = PlatformNames,
                        },
                    ],
                    Options = [BuildOptions.Target.SuppressArtifactPublishing, BuildOptions.Github.RunsOn.SetByMatrix],
                },
                new(nameof(BuildDocker))
                {
                    Options = [BuildOptions.Target.SuppressArtifactPublishing],
                },
                new(nameof(Test))
                {
                    MatrixDimensions =
                    [
                        new(nameof(JobRunsOn))
                        {
                            Values = PlatformNames,
                        },
                    ],
                    Options = [BuildOptions.Target.SuppressArtifactPublishing, BuildOptions.Github.RunsOn.SetByMatrix],
                },
                new(nameof(UiTestHeadless))
                {
                    MatrixDimensions =
                    [
                        new(nameof(JobRunsOn))
                        {
                            Values = PlatformNames,
                        },
                    ],
                    Options = [BuildOptions.Target.SuppressArtifactPublishing, BuildOptions.Github.RunsOn.SetByMatrix],
                },
                new(nameof(UiTest))
                {
                    MatrixDimensions =
                    [
                        new(nameof(JobRunsOn))
                        {
                            Values = PlatformNames,
                        },
                    ],
                    Options = [BuildOptions.Target.SuppressArtifactPublishing, BuildOptions.Github.RunsOn.SetByMatrix],
                },
                new(nameof(WaitForCopilotReview))
                {
                    Options =
                    [
                        BuildOptions.Inject.Secret(nameof(GithubToken)),
                        BuildOptions.Inject.Github.PullRequestNumber,
                    ],
                },
            ],
            Types = [WorkflowTypes.Github.Action],
            Options =
            [
                BuildOptions.Github.Concurrency.Set(TextExpressions
                        .Format($"{TextExpressions.Github.GithubWorkflow}-{TextExpressions.Github.GithubRef}")
                        .Evaluate(),
                    true),
            ],
        },
        new("Build")
        {
            Triggers =
            [
                WorkflowTriggers.Manual,
                new GitPushTrigger
                {
                    IncludedBranches = ["main", "feature/**", "patch/**"],
                },
                new GithubTrigger(new On.Release([On.Release.ReleaseType.released])),
            ],
            Targets =
            [
                new(nameof(SetupBuildInfo)),
                new(nameof(Build))
                {
                    MatrixDimensions =
                    [
                        new(nameof(JobRunsOn))
                        {
                            Values = PlatformNames,
                        },
                    ],
                    Options = [BuildOptions.Github.RunsOn.SetByMatrix],
                },
                new(nameof(BuildDocker)),
                new(nameof(Test))
                {
                    MatrixDimensions =
                    [
                        new(nameof(JobRunsOn))
                        {
                            Values = PlatformNames,
                        },
                    ],
                    Options = [BuildOptions.Github.RunsOn.SetByMatrix],
                },
                new(nameof(UiTestHeadless))
                {
                    MatrixDimensions =
                    [
                        new(nameof(JobRunsOn))
                        {
                            Values = PlatformNames,
                        },
                    ],
                    Options = [BuildOptions.Github.RunsOn.SetByMatrix],
                },
                new(nameof(UiTest))
                {
                    MatrixDimensions =
                    [
                        new(nameof(JobRunsOn))
                        {
                            Values = PlatformNames,
                        },
                    ],
                    Options = [BuildOptions.Github.RunsOn.SetByMatrix],
                },
                new(nameof(PushToRelease))
                {
                    Options =
                    [
                        BuildOptions.Inject.Secret(nameof(GithubToken)),
                        new GithubTokenPermissionsOption(new Permissions.Exact(new()
                        {
                            Contents = PermissionsLevel.Write,
                        })),
                        BuildOptions.Target.RunIfWorkflowCondition(TextExpressions
                            .Target
                            .ParamOutput(this, nameof(SetupBuildInfo), nameof(BuildVersion))
                            .Contains("-")
                            .EqualTo(false)),
                    ],
                },
                new(nameof(PublishDocs))
                {
                    Options =
                    [
                        BuildOptions.Inject.Secret(nameof(GithubToken)),
                        new GithubTokenPermissionsOption(new Permissions.Exact(new()
                        {
                            Contents = PermissionsLevel.Write,
                        })),
                        BuildOptions.Target.RunIfWorkflowCondition(TextExpressions
                            .Target
                            .ParamOutput(this, nameof(SetupBuildInfo), nameof(BuildVersion))
                            .Contains("-")
                            .EqualTo(false)),
                    ],
                },
            ],
            Types = [WorkflowTypes.Github.Action],
            Options =
            [
                BuildOptions.Github.Concurrency.Set(TextExpressions
                        .Format($"{TextExpressions.Github.GithubWorkflow}-{TextExpressions.Github.GithubRef}")
                        .Evaluate(),
                    true),
            ],
        },
        WorkflowPresets.Github.Dependabot(new()
        {
            Registries = new Dictionary<string, DependabotRegistry>
            {
                ["nuget"] = new()
                {
                    Type = RegistryType.NugetFeed,
                    Url = WorkflowLabels.Github.Dependabot.NugetUrl,
                },
            },
            Updates =
            [
                new()
                {
                    Directory = "/",
                    PackageEcosystem = WorkflowLabels.Github.Dependabot.NugetEcosystem,
                    Registries = new DependabotRegistries.Named("nuget"),
                    Groups = new Dictionary<string, DependabotGroup>
                    {
                        ["nuget-deps"] = new DependabotGroup.FromPatterns
                        {
                            Patterns = ["*"],
                        },
                    },
                    Schedule = new()
                    {
                        Interval = ScheduleInterval.Weekly,
                        Day = ScheduleDay.Saturday,
                        Time = "00:00",
                        Timezone = "Australia/Brisbane",
                    },
                    TargetBranch = "main",
                    OpenPullRequestsLimit = 10,
                },
            ],
        }),
    ];
}
