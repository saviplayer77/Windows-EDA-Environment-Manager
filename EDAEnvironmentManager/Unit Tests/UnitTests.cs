using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Xunit;

namespace EDAEnvironmentManager.Tests
{
    /// <summary>
    /// Helper fixture that creates and cleans up an isolated temporary directory per test class.
    /// </summary>
    public sealed class TempWorkspace : IDisposable
    {
        public string RootPath { get; }

        public TempWorkspace()
        {
            RootPath = Path.Combine(Path.GetTempPath(), "EDAEnvTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(RootPath);
        }

        public string CreateDummyFile(string relativePath, string content = "dummy")
        {
            string fullPath = Path.Combine(RootPath, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, content);
            return fullPath;
        }

        public string CreateDirectory(string relativePath)
        {
            string fullPath = Path.Combine(RootPath, relativePath);
            Directory.CreateDirectory(fullPath);
            return fullPath;
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(RootPath))
                    Directory.Delete(RootPath, recursive: true);
            }
            catch { }
        }
    }

    internal sealed class NullAppLogger : IAppLogger
    {
        public string BeginOperation(string kind) => $"{kind}-test";
        public void Info(string category, string message, string? operationId = null) { }
        public void Warn(string category, string message, string? operationId = null) { }
        public void Error(string category, string message, Exception? ex = null, string? operationId = null) { }
    }

    // =========================================================================
    // 1. AuditService Unit Tests (UT-001 to UT-012)
    // =========================================================================
    public class AuditServiceTests : IDisposable
    {
        private readonly TempWorkspace workspace = new();

        public void Dispose() => workspace.Dispose();

        [Fact(DisplayName = "UT-001: EvaluateToolApproval - Tool executable is detected")]
        public void UT001_EvaluateToolApproval_ToolExecutableIsDetected()
        {
            string exePath = workspace.CreateDummyFile(@"Surfer\surfer.exe");
            var service = new AuditService();
            var tool = new EdaTool
            {
                Name = "Surfer",
                Type = "surfer",
                Executable = "surfer.exe",
                WhereCommand = "nonexistent_where_cmd_ut001",
                ExpectedPaths = new List<string> { exePath }
            };

            ToolApprovalResult result = service.EvaluateToolApproval(tool);

            Assert.True(result.Approved);
            Assert.Equal("Detected", result.InstallationStatus);
            Assert.Equal(exePath, result.InstalledPath);
        }

        [Fact(DisplayName = "UT-002: EvaluateToolApproval - Tool executable is missing")]
        public void UT002_EvaluateToolApproval_ToolExecutableIsMissing()
        {
            var service = new AuditService();
            var tool = new EdaTool
            {
                Name = "GHDL",
                Type = "ghdl",
                Executable = "missing_ghdl_ut002.exe",
                WhereCommand = "missing_ghdl_ut002",
                MinimumApprovedVersion = "5.0.1",
                MaximumApprovedVersion = "6.0.0",
                ExpectedPaths = new List<string> { Path.Combine(workspace.RootPath, "missing_ghdl_ut002.exe") }
            };

            ToolApprovalResult result = service.EvaluateToolApproval(tool);

            Assert.False(result.Approved);
            Assert.Equal("Not Installed", result.InstallationStatus);
            Assert.Null(result.InstalledPath);
        }

        [Fact(DisplayName = "UT-003: EvaluateToolApproval - Tool has an approved version")]
        public void UT003_EvaluateToolApproval_ToolHasApprovedVersion()
        {
            string exePath = workspace.CreateDummyFile(@"GHDL\bin\ghdl.exe");
            var service = new AuditService(
                extensionsRootOverride: null,
                versionCommandRunner: (_, _) => "GHDL 5.1.0 (tarball) [Dunoon edition]");

            var tool = new EdaTool
            {
                Name = "GHDL",
                Type = "ghdl",
                Executable = "ghdl.exe",
                WhereCommand = "nonexistent_ghdl_ut003",
                VersionArguments = "--version",
                MinimumApprovedVersion = "5.0.1",
                MaximumApprovedVersion = "6.0.0",
                ExpectedPaths = new List<string> { exePath }
            };

            ToolApprovalResult result = service.EvaluateToolApproval(tool);

            Assert.True(result.Approved);
            Assert.Equal("5.1.0", result.Version);
            Assert.Equal(exePath, result.InstalledPath);
        }

        [Fact(DisplayName = "UT-004: EvaluateToolApproval - Tool version is below the minimum")]
        public void UT004_EvaluateToolApproval_ToolVersionBelowMinimum()
        {
            string exePath = workspace.CreateDummyFile(@"GHDL_old\bin\ghdl.exe");
            var service = new AuditService(
                extensionsRootOverride: null,
                versionCommandRunner: (_, _) => "GHDL 4.1.0");

            var tool = new EdaTool
            {
                Name = "GHDL",
                Type = "ghdl",
                Executable = "ghdl.exe",
                WhereCommand = "nonexistent_ghdl_ut004",
                VersionArguments = "--version",
                MinimumApprovedVersion = "5.0.1",
                MaximumApprovedVersion = "6.0.0",
                ExpectedPaths = new List<string> { exePath }
            };

            ToolApprovalResult result = service.EvaluateToolApproval(tool);

            Assert.False(result.Approved);
            Assert.Equal("4.1.0", result.Version);
            Assert.Contains("minimum approved version (5.0.1)", result.Reason);
        }

        [Fact(DisplayName = "UT-005: EvaluateToolApproval - Tool version is above the maximum")]
        public void UT005_EvaluateToolApproval_ToolVersionAboveMaximum()
        {
            string exePath = workspace.CreateDummyFile(@"GHDL_new\bin\ghdl.exe");
            var service = new AuditService(
                extensionsRootOverride: null,
                versionCommandRunner: (_, _) => "GHDL 7.2.0");

            var tool = new EdaTool
            {
                Name = "GHDL",
                Type = "ghdl",
                Executable = "ghdl.exe",
                WhereCommand = "nonexistent_ghdl_ut005",
                VersionArguments = "--version",
                MinimumApprovedVersion = "5.0.1",
                MaximumApprovedVersion = "6.0.0",
                ExpectedPaths = new List<string> { exePath }
            };

            ToolApprovalResult result = service.EvaluateToolApproval(tool);

            Assert.False(result.Approved);
            Assert.Equal("7.2.0", result.Version);
            Assert.Contains("maximum approved version (6.0.0)", result.Reason);
        }

        [Fact(DisplayName = "UT-006: EvaluateToolApproval - Version cannot be retrieved")]
        public void UT006_EvaluateToolApproval_VersionCannotBeRetrieved()
        {
            string exePath = workspace.CreateDummyFile(@"Vivado\bin\vivado.bat", "@echo off");
            var service = new AuditService(
                extensionsRootOverride: null,
                versionCommandRunner: (_, _) => "unparseable output");

            var tool = new EdaTool
            {
                Name = "Vivado",
                Type = "vivado",
                Executable = "vivado.bat",
                WhereCommand = "nonexistent_vivado_ut006",
                VersionArguments = "-version",
                MinimumApprovedVersion = "2019.2",
                ExpectedPaths = new List<string> { exePath }
            };

            ToolApprovalResult result = service.EvaluateToolApproval(tool);

            Assert.False(result.Approved);
            Assert.Equal("Unknown", result.Version);
            Assert.Contains("version could not be retrieved", result.Reason);
        }

        [Fact(DisplayName = "UT-007: EvaluateExtensionApproval - Approved extension is installed")]
        public void UT007_EvaluateExtensionApproval_ApprovedExtensionIsInstalled()
        {
            string extRoot = workspace.CreateDirectory("vscode_ext_ut007");
            string extFolder = workspace.CreateDirectory(@"vscode_ext_ut007\teros-technology.teroshdl-4.0.0");
            workspace.CreateDummyFile(
                @"vscode_ext_ut007\extensions.json",
                """
                [
                  {
                    "identifier": { "id": "teros-technology.teroshdl" },
                    "version": "4.0.0",
                    "relativeLocation": "teros-technology.teroshdl-4.0.0"
                  }
                ]
                """);

            var service = new AuditService(extensionsRootOverride: extRoot);
            var extension = new EdaExtension
            {
                Name = "Approved VHDL Extensions",
                ExtensionId = "teros-technology.teroshdl",
                CheckEnabled = true
            };

            var result = service.EvaluateExtensionApproval(extension);

            Assert.True(result.Approved);
            Assert.Equal(Path.GetFullPath(extFolder), result.InstalledPath);
            Assert.Equal("4.0.0", result.Version);
            Assert.Equal("TerosHDL", result.DisplayName);
        }

        [Fact(DisplayName = "UT-008: EvaluateExtensionApproval - Extension is not installed")]
        public void UT008_EvaluateExtensionApproval_ExtensionIsNotInstalled()
        {
            string extRoot = workspace.CreateDirectory("vscode_ext_ut008");
            workspace.CreateDummyFile(@"vscode_ext_ut008\extensions.json", "[]");

            var service = new AuditService(extensionsRootOverride: extRoot);
            var extension = new EdaExtension
            {
                Name = "Approved VHDL Extensions",
                ExtensionId = "teros-technology.teroshdl"
            };

            var result = service.EvaluateExtensionApproval(extension);

            Assert.False(result.Approved);
            Assert.Null(result.InstalledPath);
            Assert.Equal("Not Available", result.Version);
        }

        [Fact(DisplayName = "UT-009: EvaluateExtensionApproval - Extension directory is missing")]
        public void UT009_EvaluateExtensionApproval_ExtensionDirectoryIsMissing()
        {
            string extRoot = workspace.CreateDirectory("vscode_ext_ut009");
            workspace.CreateDummyFile(
                @"vscode_ext_ut009\extensions.json",
                """
                [
                  {
                    "identifier": { "id": "teros-technology.teroshdl" },
                    "version": "4.0.0",
                    "relativeLocation": "missing-folder-4.0.0"
                  }
                ]
                """);

            var service = new AuditService(extensionsRootOverride: extRoot);
            var extension = new EdaExtension
            {
                Name = "Approved VHDL Extensions",
                ExtensionId = "teros-technology.teroshdl"
            };

            var result = service.EvaluateExtensionApproval(extension);

            Assert.False(result.Approved);
            Assert.Null(result.InstalledPath);
        }

        [Fact(DisplayName = "UT-010: EvaluateExtensionApproval - Extension identifier does not match")]
        public void UT010_EvaluateExtensionApproval_ExtensionIdentifierDoesNotMatch()
        {
            string extRoot = workspace.CreateDirectory("vscode_ext_ut010");
            workspace.CreateDirectory(@"vscode_ext_ut010\ms-python.python-2026.1.0");
            workspace.CreateDummyFile(
                @"vscode_ext_ut010\extensions.json",
                """
                [
                  {
                    "identifier": { "id": "ms-python.python" },
                    "version": "2026.1.0",
                    "relativeLocation": "ms-python.python-2026.1.0"
                  }
                ]
                """);

            var service = new AuditService(extensionsRootOverride: extRoot);
            var extension = new EdaExtension
            {
                Name = "Approved VHDL Extensions",
                ExtensionId = "teros-technology.teroshdl",
                ApprovedExtensions = new List<string> { "teros-technology.teroshdl" }
            };

            var result = service.EvaluateExtensionApproval(extension);

            Assert.False(result.Approved);
            Assert.Null(result.InstalledPath);
        }

        [Fact(DisplayName = "UT-011: GetExtensionDisplayName - Extension display name is available")]
        public void UT011_GetExtensionDisplayName_Available()
        {
            var service = new AuditService();

            Assert.Equal("TerosHDL", service.GetExtensionDisplayName("teros-technology.teroshdl"));
            Assert.Equal("VHDL by VHDLwhiz", service.GetExtensionDisplayName("vhdlwhiz.vhdl-by-vhdlwhiz"));
        }

        [Fact(DisplayName = "UT-012: GetExtensionDisplayName - Extension display name is unavailable")]
        public void UT012_GetExtensionDisplayName_Unavailable()
        {
            var service = new AuditService();

            string fallback = service.GetExtensionDisplayName("unknown.custom-extension");

            Assert.Equal("unknown.custom-extension", fallback);
        }
    }

    // =========================================================================
    // 2. SmokeTestService Unit Tests (UT-013 to UT-023)
    // =========================================================================
    public class SmokeTestServiceTests : IDisposable
    {
        private readonly TempWorkspace workspace = new();

        public void Dispose() => workspace.Dispose();

        private sealed class StubAuditService : AuditService
        {
            public ToolApprovalResult NextToolResult { get; set; } = new();
            public (bool Approved, string? InstalledPath, string Version, string DisplayName) NextExtensionResult { get; set; }

            public override ToolApprovalResult EvaluateToolApproval(EdaTool tool) => NextToolResult;
            public override (bool Approved, string? InstalledPath, string Version, string DisplayName) EvaluateExtensionApproval(EdaExtension extension)
                => NextExtensionResult;
        }

        [Fact(DisplayName = "UT-013: EnsureToolApproved - Tool satisfies approval requirements")]
        public void UT013_EnsureToolApproved_SatisfiesRequirements()
        {
            string exePath = workspace.CreateDummyFile("ghdl.exe");
            var stubAudit = new StubAuditService
            {
                NextToolResult = new ToolApprovalResult
                {
                    Approved = true,
                    InstalledPath = exePath,
                    Version = "5.1.0"
                }
            };
            var service = new SmokeTestService(stubAudit);

            var result = service.EnsureToolApproved(new EdaTool { Name = "GHDL" });

            Assert.True(result.Approved);
            Assert.Equal(exePath, result.ResolvedPath);
        }

        [Fact(DisplayName = "UT-014: EnsureToolApproved - Tool fails approval requirements")]
        public void UT014_EnsureToolApproved_FailsRequirements()
        {
            var stubAudit = new StubAuditService
            {
                NextToolResult = new ToolApprovalResult
                {
                    Approved = false,
                    InstalledPath = null,
                    Reason = "Version is below the minimum approved version (5.0.1)."
                }
            };
            var service = new SmokeTestService(stubAudit);

            var result = service.EnsureToolApproved(new EdaTool { Name = "GHDL" });

            Assert.False(result.Approved);
            Assert.Null(result.ResolvedPath);
            Assert.Contains("minimum approved version", result.Message);
        }

        [Fact(DisplayName = "UT-015: EnsureToolApproved - Fallback executable path is supplied")]
        public void UT015_EnsureToolApproved_FallbackExecutablePathSupplied()
        {
            string fallbackExe = workspace.CreateDummyFile("fallback_surfer.exe");
            var stubAudit = new StubAuditService
            {
                NextToolResult = new ToolApprovalResult { Approved = false, InstalledPath = null }
            };
            var service = new SmokeTestService(stubAudit);

            var validFallback = service.EnsureToolApproved(new EdaTool { Name = "Surfer" }, fallbackExe);
            var missingFallback = service.EnsureToolApproved(new EdaTool { Name = "Surfer" }, Path.Combine(workspace.RootPath, "nope.exe"));

            Assert.True(validFallback.Approved);
            Assert.Equal(fallbackExe, validFallback.ResolvedPath);
            Assert.False(missingFallback.Approved);
            Assert.Null(missingFallback.ResolvedPath);
        }

        [Fact(DisplayName = "UT-016: EnsureExtensionApproved - Extension satisfies approval requirements")]
        public void UT016_EnsureExtensionApproved_SatisfiesRequirements()
        {
            string extDir = workspace.CreateDirectory("teroshdl");
            var stubAudit = new StubAuditService
            {
                NextExtensionResult = (true, extDir, "4.0.0", "TerosHDL")
            };
            var service = new SmokeTestService(stubAudit);

            var result = service.EnsureExtensionApproved(new EdaExtension { Name = "TerosHDL" });

            Assert.True(result.Approved);
            Assert.Equal(extDir, result.ResolvedFolder);
        }

        [Fact(DisplayName = "UT-017: EnsureExtensionApproved - Extension fails approval requirements")]
        public void UT017_EnsureExtensionApproved_FailsRequirements()
        {
            var stubAudit = new StubAuditService
            {
                NextExtensionResult = (false, null, "Not Available", "Approved VHDL Extensions")
            };
            var service = new SmokeTestService(stubAudit);

            var result = service.EnsureExtensionApproved(new EdaExtension { Name = "Approved VHDL Extensions" });

            Assert.False(result.Approved);
            Assert.Null(result.ResolvedFolder);
            Assert.Contains("was not found", result.Message);
        }

        [Fact(DisplayName = "UT-018: CreateSurferTestVcd - Generate waveform test file")]
        public void UT018_CreateSurferTestVcd_GeneratesValidWaveform()
        {
            var service = new SmokeTestService(new AuditService());

            string vcd = service.CreateSurferTestVcd(new List<string> { "clk", "data" });

            Assert.Contains("$var wire 1 sig0 clk $end", vcd);
            Assert.Contains("$var wire 1 sig1 data $end", vcd);
            Assert.Contains("$enddefinitions $end", vcd);
            Assert.Contains("#0", vcd);
            Assert.Contains("#20", vcd);
        }

        [Fact(DisplayName = "UT-019: CreateSurferTestVcd - Generate waveform with an empty signal list")]
        public void UT019_CreateSurferTestVcd_EmptySignalList()
        {
            var service = new SmokeTestService(new AuditService());

            string vcd = service.CreateSurferTestVcd(new List<string>());

            Assert.Contains("$scope module smoke_test $end", vcd);
            Assert.Contains("$upscope $end", vcd);
            Assert.Contains("$enddefinitions $end", vcd);
            Assert.DoesNotContain("$var wire", vcd);
        }

        [Fact(DisplayName = "UT-020: ExecuteGhdlPipeline - GHDL pipeline succeeds")]
        public void UT020_ExecuteGhdlPipeline_Succeeds()
        {
            var service = new SmokeTestService(
                auditService: new AuditService(),
                vivadoRunner: null,
                ghdlRunner: (_, _, args) =>
                    args[0] == "-r"
                        ? (0, "GHDL simulation works!")
                        : (0, ""));

            var settings = new SmokeTestSettings
            {
                TestFile = "smoke_test.vhd",
                Entity = "smoke_test",
                Standard = "08",
                Source = "entity smoke_test is end;",
                ExpectedOutput = "GHDL simulation works!"
            };

            var result = service.ExecuteGhdlPipeline(settings, "ghdl.exe");

            Assert.True(result.Success);
            Assert.Contains("GHDL smoke test passed!", result.Details);
        }

        [Fact(DisplayName = "UT-021: ExecuteGhdlPipeline - GHDL pipeline encounters an error")]
        public void UT021_ExecuteGhdlPipeline_EncountersError()
        {
            var service = new SmokeTestService(
                auditService: new AuditService(),
                vivadoRunner: null,
                ghdlRunner: (_, _, args) =>
                    args[0] == "-a"
                        ? (1, "smoke_test.vhd:1:1: syntax error")
                        : (0, ""));

            var settings = new SmokeTestSettings
            {
                TestFile = "smoke_test.vhd",
                Entity = "smoke_test",
                Standard = "08",
                Source = "invalid vhdl",
                ExpectedOutput = "GHDL simulation works!"
            };

            var result = service.ExecuteGhdlPipeline(settings, "ghdl.exe");

            Assert.False(result.Success);
            Assert.Contains("GHDL analysis failed", result.Details);
            Assert.Contains("syntax error", result.Details);
        }

        [Fact(DisplayName = "UT-022: ExecuteVivadoSmokeTest - Vivado batch test succeeds")]
        public void UT022_ExecuteVivadoSmokeTest_Succeeds()
        {
            var service = new SmokeTestService(
                auditService: new AuditService(),
                vivadoRunner: (_, _) => (0, "VIVADO_SMOKE_TEST_PASSED", false),
                ghdlRunner: null);

            var settings = new SmokeTestSettings
            {
                TestFile = "vivado_smoke_test.tcl",
                ExpectedOutput = "VIVADO_SMOKE_TEST_PASSED"
            };

            var result = service.ExecuteVivadoSmokeTest(settings, @"C:\Xilinx\Vivado\2026.1\bin\vivado.bat");

            Assert.True(result.Success);
            Assert.Contains("Vivado smoke test passed!", result.Details);
        }

        [Fact(DisplayName = "UT-023: ExecuteVivadoSmokeTest - Vivado batch test fails")]
        public void UT023_ExecuteVivadoSmokeTest_Fails()
        {
            var service = new SmokeTestService(
                auditService: new AuditService(),
                vivadoRunner: (_, _) => (1, "ERROR: [Common 17-165] Too many positional options", false),
                ghdlRunner: null);

            var settings = new SmokeTestSettings
            {
                TestFile = "vivado_smoke_test.tcl",
                ExpectedOutput = "VIVADO_SMOKE_TEST_PASSED"
            };

            var result = service.ExecuteVivadoSmokeTest(settings, @"C:\Xilinx\Vivado\2026.1\bin\vivado.bat");

            Assert.False(result.Success);
            Assert.Contains("Vivado exited with an error", result.Details);
        }
    }

    // =========================================================================
    // 3. RemediationService Unit Tests (UT-024 to UT-038)
    // =========================================================================
    public class RemediationServiceTests : IDisposable
    {
        private readonly TempWorkspace workspace = new();

        public void Dispose() => workspace.Dispose();

        private sealed class SequenceAuditService : AuditService
        {
            private readonly Queue<(bool Approved, string? InstalledPath, string Version, string DisplayName)> extSequence = new();
            public ToolApprovalResult ToolResult { get; set; } = new();

            public void EnqueueExtensionResult((bool Approved, string? InstalledPath, string Version, string DisplayName) item)
                => extSequence.Enqueue(item);

            public override ToolApprovalResult EvaluateToolApproval(EdaTool tool) => ToolResult;

            public override (bool Approved, string? InstalledPath, string Version, string DisplayName) EvaluateExtensionApproval(EdaExtension extension)
                => extSequence.Count > 1 ? extSequence.Dequeue() : extSequence.Peek();
        }

        [Fact(DisplayName = "UT-024: BuildExtensionTarget - Default extension identifier")]
        public void UT024_BuildExtensionTarget_DefaultExtensionIdentifier()
        {
            var source = new EdaExtension { ExtensionId = "" };

            EdaExtension target = RemediationService.BuildExtensionTarget(source);

            Assert.Equal("teros-technology.teroshdl", target.ExtensionId);
            Assert.Contains("teros-technology.teroshdl", target.ApprovedExtensions);
        }

        [Fact(DisplayName = "UT-025: BuildExtensionTarget - Custom extension identifier")]
        public void UT025_BuildExtensionTarget_CustomExtensionIdentifier()
        {
            var source = new EdaExtension
            {
                Name = "VHDL by VHDLwhiz",
                ApprovedExtensions = new List<string> { "vhdlwhiz.vhdl-by-vhdlwhiz" }
            };

            EdaExtension target = RemediationService.BuildExtensionTarget(source);

            Assert.Equal("VHDL by VHDLwhiz", target.Name);
            Assert.Contains("vhdlwhiz.vhdl-by-vhdlwhiz", target.ApprovedExtensions);
        }

        [Fact(DisplayName = "UT-026: BuildManualInstructions - Tool has custom instructions")]
        public void UT026_BuildManualInstructions_CustomInstructions()
        {
            var tool = new EdaTool
            {
                Name = "Surfer",
                Remediation = new RemediationSettings
                {
                    Instructions = new List<string> { "Download binary.", "Extract archive." }
                }
            };

            string text = RemediationService.BuildManualInstructions(tool);

            Assert.Contains("1.  Download binary.", text);
            Assert.Contains("2.  Extract archive.", text);
        }

        [Fact(DisplayName = "UT-027: BuildManualInstructions - Tool has no custom instructions")]
        public void UT027_BuildManualInstructions_NoCustomInstructions()
        {
            var tool = new EdaTool
            {
                Name = "CustomTool",
                Remediation = new RemediationSettings()
            };

            string text = RemediationService.BuildManualInstructions(tool);

            Assert.Contains("Download and install CustomTool from its official source.", text);
            Assert.Contains("Ensure the executable is available on PATH", text);
        }

        [Fact(DisplayName = "UT-028: BuildManualInstructions - Tool has an official download URL")]
        public void UT028_BuildManualInstructions_IncludesDownloadUrl()
        {
            var tool = new EdaTool
            {
                Name = "Surfer",
                Remediation = new RemediationSettings
                {
                    DownloadUrl = "https://surfer-project.org/"
                }
            };

            string text = RemediationService.BuildManualInstructions(tool);

            Assert.Contains("https://surfer-project.org/", text);
        }

        [Fact(DisplayName = "UT-029: ResolveVsCodeCliPath - VS Code CLI is available")]
        public void UT029_ResolveVsCodeCliPath_Available()
        {
            string fakeCodeCmd = workspace.CreateDummyFile(@"VSCode\bin\code.cmd", "@echo off");

            string resolved = RemediationService.ResolveVsCodeCliPath(new[] { fakeCodeCmd, "code" });

            Assert.Equal(fakeCodeCmd, resolved);
        }

        [Fact(DisplayName = "UT-030: ResolveVsCodeCliPath - VS Code CLI is unavailable")]
        public void UT030_ResolveVsCodeCliPath_Unavailable()
        {
            string missingPath = Path.Combine(workspace.RootPath, @"MissingVSCode\bin\code.cmd");
            string expectedFallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Microsoft VS Code", "bin", "code.cmd");

            string resolved = RemediationService.ResolveVsCodeCliPath(new[] { missingPath, "code" });

            Assert.Equal(expectedFallback, resolved);
        }

        [Fact(DisplayName = "UT-031: VerifyToolInstallation - Installation satisfies manifest requirements")]
        public void UT031_VerifyToolInstallation_SatisfiesRequirements()
        {
            var stubAudit = new SequenceAuditService
            {
                ToolResult = new ToolApprovalResult
                {
                    Approved = true,
                    InstalledPath = @"C:\Tools\ghdl.exe",
                    Version = "6.0.0",
                    InstallationStatus = "Detected"
                }
            };
            var service = new RemediationService(stubAudit, null, null, new NullAppLogger());

            ToolApprovalResult result = service.VerifyToolInstallation(new EdaTool { Name = "GHDL" });

            Assert.True(result.Approved);
            Assert.Equal("6.0.0", result.Version);
        }

        [Fact(DisplayName = "UT-032: VerifyToolInstallation - Installation does not satisfy manifest requirements")]
        public void UT032_VerifyToolInstallation_FailsRequirements()
        {
            var stubAudit = new SequenceAuditService
            {
                ToolResult = new ToolApprovalResult
                {
                    Approved = false,
                    InstallationStatus = "Not Installed",
                    Reason = "Executable was not found in PATH or the manifest search locations."
                }
            };
            var service = new RemediationService(stubAudit, null, null, new NullAppLogger());

            ToolApprovalResult result = service.VerifyToolInstallation(new EdaTool { Name = "GHDL" });

            Assert.False(result.Approved);
        }

        [Fact(DisplayName = "UT-033: VerifyExtensionInstallationAsync - Extension becomes available after installation")]
        public async Task UT033_VerifyExtensionInstallationAsync_BecomesAvailable()
        {
            var stubAudit = new SequenceAuditService();
            stubAudit.EnqueueExtensionResult((false, null, "Not Available", "TerosHDL"));
            stubAudit.EnqueueExtensionResult((true, @"C:\Users\Test\.vscode\extensions\teroshdl", "4.0.0", "TerosHDL"));

            var service = new RemediationService(stubAudit, null, null, new NullAppLogger());

            var result = await service.VerifyExtensionInstallationAsync(
                new EdaExtension { Name = "TerosHDL" },
                maxRetries: 2,
                delayMs: 1);

            Assert.True(result.Approved);
            Assert.Equal("4.0.0", result.Version);
            Assert.Equal("TerosHDL", result.DisplayName);
        }

        [Fact(DisplayName = "UT-034: VerifyExtensionInstallationAsync - Extension remains unavailable")]
        public async Task UT034_VerifyExtensionInstallationAsync_RemainsUnavailable()
        {
            var stubAudit = new SequenceAuditService();
            stubAudit.EnqueueExtensionResult((false, null, "Not Available", "TerosHDL"));

            var service = new RemediationService(stubAudit, null, null, new NullAppLogger());

            var result = await service.VerifyExtensionInstallationAsync(
                new EdaExtension { Name = "TerosHDL" },
                maxRetries: 2,
                delayMs: 1);

            Assert.False(result.Approved);
            Assert.Null(result.InstalledPath);
        }

        [Fact(DisplayName = "UT-035: InstallWingetPackageAsync - Package installation succeeds")]
        public async Task UT035_InstallWingetPackageAsync_Succeeds()
        {
            var service = new RemediationService(
                auditService: new AuditService(),
                processRunner: (_, onOutput) =>
                {
                    onOutput?.Invoke("Successfully installed");
                    return Task.FromResult((0, "Successfully installed"));
                },
                logger: new NullAppLogger());

            var result = await service.InstallWingetPackageAsync("ghdl.ghdl.ucrt64.mcode", "6.0.0");

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("Successfully installed", result.Output);
        }

        [Fact(DisplayName = "UT-036: InstallWingetPackageAsync - Package installation fails")]
        public async Task UT036_InstallWingetPackageAsync_Fails()
        {
            var service = new RemediationService(
                auditService: new AuditService(),
                processRunner: (_, _) => Task.FromResult((1, "[Error] No package found matching input criteria.")),
                logger: new NullAppLogger());

            var result = await service.InstallWingetPackageAsync("Invalid.Package", "1.0.0");

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("No package found", result.Output);
        }

        [Fact(DisplayName = "UT-037: InstallExtensionAsync - Extension installation succeeds")]
        public async Task UT037_InstallExtensionAsync_Succeeds()
        {
            var service = new RemediationService(
                auditService: new AuditService(),
                processRunner: (_, _) => Task.FromResult((0, "Extension 'teros-technology.teroshdl' was successfully installed.")),
                vsCodeCliResolver: () => "code.cmd",
                logger: new NullAppLogger());

            bool installed = await service.InstallExtensionAsync("teros-technology.teroshdl");

            Assert.True(installed);
        }

        [Fact(DisplayName = "UT-038: InstallExtensionAsync - Extension installation fails")]
        public async Task UT038_InstallExtensionAsync_Fails()
        {
            var service = new RemediationService(
                auditService: new AuditService(),
                processRunner: (_, _) => Task.FromResult((1, "Extension not found")),
                vsCodeCliResolver: () => "code.cmd",
                logger: new NullAppLogger());

            bool installed = await service.InstallExtensionAsync("nonexistent.extension");

            Assert.False(installed);
        }
    }

    // =========================================================================
    // 4. RollbackManager Unit Tests (UT-039 to UT-043)
    // =========================================================================
    public class RollbackManagerTests : IDisposable
    {
        private readonly TempWorkspace workspace = new();

        public void Dispose() => workspace.Dispose();

        [Fact(DisplayName = "UT-039: RollbackAsync - Blocks when PackageId is missing")]
        public async Task UT039_RollbackAsync_MissingPackageId_Blocked()
        {
            var recordedVerbs = new List<string>();
            var remediation = new RemediationService(
                auditService: new AuditService(),
                processRunner: (psi, _) =>
                {
                    recordedVerbs.Add(psi.ArgumentList[0]);
                    return Task.FromResult((0, "OK"));
                },
                logger: new NullAppLogger());

            var manager = new RollbackManager(remediation);
            var record = new OperationHistoryRecord
            {
                OperationId = "op-039",
                ToolName = "CustomTool",
                Action = "Installation",
                PreviousVersion = "Not installed",
                InstalledVersion = "1.0.0",
                PackageId = null
            };

            RollbackResult result = await manager.RollbackAsync(record, manifest: null);

            Assert.False(result.Success);
            Assert.Equal("Rollback Blocked", result.ActionPerformed);
            Assert.Empty(recordedVerbs);
        }

        [Fact(DisplayName = "UT-040: RollbackAsync - Uninstalls when prior version is unknown")]
        public async Task UT040_RollbackAsync_NoPreviousVersion_Uninstalls()
        {
            var recordedArgs = new List<string>();
            var remediation = new RemediationService(
                auditService: new AuditService(),
                processRunner: (psi, _) =>
                {
                    recordedArgs.Add(string.Join(" ", psi.ArgumentList));
                    return Task.FromResult((0, "Uninstalled"));
                },
                logger: new NullAppLogger());

            var manager = new RollbackManager(remediation);
            var record = new OperationHistoryRecord
            {
                OperationId = "op-040",
                ToolName = "GHDL",
                Action = "Installation",
                PreviousVersion = "Not installed",
                InstalledVersion = "6.0.0",
                PackageId = "ghdl.ghdl.ucrt64.mcode"
            };

            RollbackResult result = await manager.RollbackAsync(record, manifest: null);

            Assert.True(result.Success);
            Assert.Equal("Uninstall", result.ActionPerformed);
            Assert.Equal("Not installed", result.RolledBackVersion);
            Assert.Single(recordedArgs);
            Assert.StartsWith("uninstall --id ghdl.ghdl.ucrt64.mcode", recordedArgs[0]);
        }

        [Fact(DisplayName = "UT-041: RollbackAsync - Reinstalls pinned previous version")]
        public async Task UT041_RollbackAsync_KnownPreviousVersion_Reinstalls()
        {
            string targetDir = workspace.CreateDirectory(@"Tools\GHDL");
            var recordedArgs = new List<string>();
            var remediation = new RemediationService(
                auditService: new AuditService(),
                processRunner: (psi, _) =>
                {
                    recordedArgs.Add(string.Join(" ", psi.ArgumentList));
                    return Task.FromResult((0, "OK"));
                },
                logger: new NullAppLogger());

            var manager = new RollbackManager(remediation);
            var record = new OperationHistoryRecord
            {
                OperationId = "op-041",
                ToolName = "GHDL",
                Action = "Upgrade",
                PreviousVersion = "5.1.0",
                InstalledVersion = "6.0.0",
                Location = targetDir,
                PackageId = "ghdl.ghdl.ucrt64.mcode"
            };

            RollbackResult result = await manager.RollbackAsync(record, manifest: null);

            Assert.True(result.Success);
            Assert.Equal("Restore Version", result.ActionPerformed);
            Assert.Equal("5.1.0", result.RolledBackVersion);
            Assert.Equal(2, recordedArgs.Count);
            Assert.StartsWith("uninstall ", recordedArgs[0]);
            Assert.Contains("--version 5.1.0", recordedArgs[1]);
            Assert.Contains($"--location {targetDir}", recordedArgs[1]);
        }

        [Fact(DisplayName = "UT-042: RollbackAsync - Extension rollback blocks when extension ID is missing")]
        public async Task UT042_RollbackAsync_ExtensionMissingId_Blocked()
        {
            var remediation = new RemediationService(
                auditService: null,
                processRunner: null,
                logger: new NullAppLogger());
            var manager = new RollbackManager(remediation);
            var record = new OperationHistoryRecord
            {
                OperationId = "op-042",
                ToolName = "TerosHDL",
                Action = "Extension Install",
                PackageId = ""
            };

            RollbackResult result = await manager.RollbackAsync(record, manifest: null);

            Assert.False(result.Success);
            Assert.Equal("Extension Uninstall Blocked", result.ActionPerformed);
        }

        [Fact(DisplayName = "UT-043: RollbackAsync - Extension rollback blocks when code.cmd is missing")]
        public async Task UT043_RollbackAsync_ExtensionMissingCli_Blocked()
        {
            string missingVsCodeDir = Path.Combine(workspace.RootPath, "NoVSCode");
            var remediation = new RemediationService(
                auditService: null,
                processRunner: null,
                logger: new NullAppLogger());
            var manager = new RollbackManager(remediation);
            var manifest = new EdaManifest
            {
                Tools = new List<EdaTool>
                {
                    new()
                    {
                        Name = "Visual Studio Code",
                        Type = "vscode",
                        ExpectedPaths = new List<string> { missingVsCodeDir }
                    }
                }
            };
            var record = new OperationHistoryRecord
            {
                OperationId = "op-043",
                ToolName = "TerosHDL",
                Action = "Extension Install",
                Location = missingVsCodeDir,
                PackageId = "teros-technology.teroshdl"
            };

            RollbackResult result = await manager.RollbackAsync(record, manifest);

            Assert.False(result.Success);
            Assert.Equal("Extension Uninstall Blocked", result.ActionPerformed);
            Assert.Contains("Could not locate VS Code CLI", result.Details);
        }
    }

    // =========================================================================
    // 5. OperationHistoryRepository Unit Tests (UT-044 to UT-047)
    // =========================================================================
    public class OperationHistoryRepositoryTests : IDisposable
    {
        private readonly TempWorkspace workspace = new();

        public void Dispose() => workspace.Dispose();

        [Fact(DisplayName = "UT-044: LoadAll - Returns empty list when storage file does not exist")]
        public void UT044_LoadAll_MissingFile_ReturnsEmpty()
        {
            string path = Path.Combine(workspace.RootPath, "History", "missing.json");
            var repo = new OperationHistoryRepository(path);

            IReadOnlyList<OperationHistoryRecord> records = repo.LoadAll();

            Assert.Empty(records);
        }

        [Fact(DisplayName = "UT-045: Append and LoadAll - Persists and reloads records")]
        public void UT045_AppendAndLoadAll_RoundTrips()
        {
            string path = Path.Combine(workspace.RootPath, "History", "history.json");
            var repo = new OperationHistoryRepository(path);
            var record = new OperationHistoryRecord
            {
                OperationId = "winget-1234",
                ToolName = "GHDL",
                Action = "Installation",
                PreviousVersion = "Not installed",
                InstalledVersion = "6.0.0",
                Status = "Successful",
                IsReversible = true,
                PackageId = "ghdl.ghdl.ucrt64.mcode"
            };

            repo.Append(record);
            IReadOnlyList<OperationHistoryRecord> loaded = repo.LoadAll();

            Assert.Single(loaded);
            Assert.Equal("winget-1234", loaded[0].OperationId);
            Assert.True(loaded[0].IsReversible);
        }

        [Fact(DisplayName = "UT-046: MarkRolledBack - Updates status, version, and IsReversible")]
        public void UT046_MarkRolledBack_UpdatesMatchingRecord()
        {
            string path = Path.Combine(workspace.RootPath, "History", "history.json");
            var repo = new OperationHistoryRepository(path);
            repo.Append(new OperationHistoryRecord
            {
                OperationId = "winget-9999",
                ToolName = "GHDL",
                Action = "Upgrade",
                PreviousVersion = "5.1.0",
                InstalledVersion = "6.0.0",
                Status = "Successful",
                IsReversible = true,
                PackageId = "ghdl.ghdl.ucrt64.mcode"
            });

            repo.MarkRolledBack("winget-9999", "5.1.0");
            OperationHistoryRecord updated = Assert.Single(repo.LoadAll());

            Assert.Equal("Rolled back", updated.Status);
            Assert.Equal("5.1.0", updated.InstalledVersion);
            Assert.False(updated.IsReversible);
        }

        [Fact(DisplayName = "UT-047: MarkRolledBack - No-op when OperationId is not found")]
        public void UT047_MarkRolledBack_UnknownId_DoesNotModifyExisting()
        {
            string path = Path.Combine(workspace.RootPath, "History", "history.json");
            var repo = new OperationHistoryRepository(path);
            repo.Append(new OperationHistoryRecord
            {
                OperationId = "winget-1",
                ToolName = "Surfer",
                Status = "Successful",
                IsReversible = true
            });

            repo.MarkRolledBack("does-not-exist", "1.0.0");
            OperationHistoryRecord loaded = Assert.Single(repo.LoadAll());

            Assert.Equal("Successful", loaded.Status);
            Assert.True(loaded.IsReversible);
        }
    }

    // =========================================================================
    // 6. OperationHistoryForm UI / Undo Tests (UT-048 to UT-051)
    // =========================================================================
    public class OperationHistoryFormTests
    {
        private static void RunOnSta(Action action)
        {
            Exception? caught = null;
            var thread = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    caught = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            if (caught != null)
                throw new AggregateException(caught);
        }

        private static IEnumerable<Control> Descendants(Control root)
        {
            foreach (Control child in root.Controls)
            {
                yield return child;
                foreach (Control desc in Descendants(child))
                    yield return desc;
            }
        }

        [Fact(DisplayName = "UT-048: OperationHistoryForm - Empty history renders Empty badge and Can undo label")]
        public void UT048_EmptyHistory_RendersExpectedLabels()
        {
            RunOnSta(() =>
            {
                using var form = new OperationHistoryForm(Array.Empty<OperationHistoryRecord>());
                var labels = Descendants(form).OfType<Label>().ToList();

                Assert.Contains(labels, l => l.Text == "Empty");
                Assert.Contains(labels, l => l.Text == "Can undo");
            });
        }

        [Fact(DisplayName = "UT-049: OperationHistoryForm - Legacy Rolled back status displays as Undone and disables Undo")]
        public void UT049_LegacyRolledBack_DisplaysUndoneAndDisablesButton()
        {
            RunOnSta(() =>
            {
                var records = new[]
                {
                    new OperationHistoryRecord
                    {
                        OperationId = "op-legacy",
                        ToolName = "GHDL",
                        Action = "Upgrade",
                        PreviousVersion = "5.1.0",
                        InstalledVersion = "5.1.0",
                        Status = "Rolled back",
                        IsReversible = true
                    }
                };

                using var form = new OperationHistoryForm(records);
                var pill = Descendants(form).OfType<Label>().FirstOrDefault(l => l.Name == "statusPill");
                var undoBtn = Descendants(form).OfType<Button>().FirstOrDefault(b => b.Name == "rollbackButton");

                Assert.NotNull(pill);
                Assert.Equal("Undone", pill!.Text);
                Assert.NotNull(undoBtn);
                Assert.Equal("Undo", undoBtn!.Text);
                Assert.False(undoBtn.Enabled);
            });
        }

        [Fact(DisplayName = "UT-050: OperationHistoryForm - RefreshRecords updates stats and card count")]
        public void UT050_RefreshRecords_UpdatesStats()
        {
            RunOnSta(() =>
            {
                using var form = new OperationHistoryForm(Array.Empty<OperationHistoryRecord>());

                form.RefreshRecords(new[]
                {
                    new OperationHistoryRecord { ToolName = "GHDL", Status = "Successful", IsReversible = true },
                    new OperationHistoryRecord { ToolName = "Surfer", Status = "Failed", IsReversible = false }
                });

                var labels = Descendants(form).OfType<Label>().Where(l => l.Font.Size >= 20f).Select(l => l.Text).ToList();
                Assert.Contains("2", labels);
                Assert.Contains("1", labels);
            });
        }

        [Fact(DisplayName = "UT-051: OperationHistoryForm - Reversible record enables Undo button")]
        public void UT051_ReversibleRecord_EnablesUndoButton()
        {
            RunOnSta(() =>
            {
                bool callbackInvoked = false;
                var records = new[]
                {
                    new OperationHistoryRecord
                    {
                        OperationId = "op-rev",
                        ToolName = "TerosHDL",
                        Action = "Extension Install",
                        Status = "Successful",
                        IsReversible = true,
                        PackageId = "teros-technology.teroshdl"
                    }
                };

                using var form = new OperationHistoryForm(records, _ =>
                {
                    callbackInvoked = true;
                    return Task.FromResult(true);
                });

                var undoBtn = Descendants(form).OfType<Button>().FirstOrDefault(b => b.Name == "rollbackButton");

                Assert.NotNull(undoBtn);
                Assert.Equal("Undo", undoBtn!.Text);
                Assert.True(undoBtn.Enabled);
                Assert.False(callbackInvoked);
            });
        }
    }
}
