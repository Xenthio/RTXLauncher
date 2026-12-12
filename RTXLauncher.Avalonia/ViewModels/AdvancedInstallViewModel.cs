using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using RTXLauncher.Core.Models;
using RTXLauncher.Core.Services;
using RTXLauncher.Core.Utilities;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace RTXLauncher.Avalonia.ViewModels;

public partial class AdvancedInstallViewModel : PageViewModel
{
	[ObservableProperty] private string _vanillaInstallPath = "Error Fetching Path";
	[ObservableProperty] private string _vanillaInstallType = "Error Fetching Install Type";
	[ObservableProperty] private string _rtxInstallPath = "Error Fetching Path";
	[ObservableProperty] private string _rtxInstallType = "Error Fetching Install Type";
	[ObservableProperty] private string _gameVersionDate = "Unknown";
	[ObservableProperty] private bool _isBusy;
	[ObservableProperty] private string? _manualVanillaPath;
	private readonly IMessenger _messenger;
	private readonly GitHubService _githubService;
	private readonly GarrysModInstallService _garrysModInstallService;
	private readonly PackageInstallService _packageInstallService;
	private readonly GarrysModUpdateService _garrysModUpdateService;
	private readonly PatchingService _patchingService;
	private readonly InstalledPackagesService _installedPackagesService;
	private readonly DepotDowngradeService _depotDowngradeService;

	// THE SCALABLE LIST OF PACKAGES
	public ObservableCollection<InstallablePackageViewModel> Packages { get; } = new();

	public AdvancedInstallViewModel(IMessenger messenger,
				GitHubService githubService,
				PackageInstallService packageInstallService,
				PatchingService patchingService,
				GarrysModInstallService installService,
				GarrysModUpdateService updateService,
				InstalledPackagesService installedPackagesService,
				DepotDowngradeService depotDowngradeService)
	{
		Header = "Advanced Install";

		_messenger = messenger;
		_githubService = githubService;
		_packageInstallService = packageInstallService;
		_patchingService = patchingService;
		_garrysModInstallService = installService;
		_garrysModUpdateService = updateService;
		_installedPackagesService = installedPackagesService;
		_depotDowngradeService = depotDowngradeService;

		// Listen for package updates to refresh all package displays
		_messenger.Register<PackagesUpdatedMessage>(this, (recipient, message) =>
		{
			_ = RefreshAllPackagesAsync();
		});

		_messenger.Register<InstallPathChangedMessage>(this, (recipient, message) =>
		{
			RefreshInstallInfo();
			_ = RefreshAllPackagesAsync();
		});

		// To add a new package, you just add it to this list! OpenRemix and its
		// shader API proxy replace RTX Remix, its binary patches and the fixes
		// package (PatcherPackageViewModel, FixesPackageViewModel).
		Packages.Add(new ReleasePackageViewModel(_githubService, _messenger, _installedPackagesService, () => ManualVanillaPath, new ReleasePackage(
			"OpenRemix",
			PackageInstallService.OpenRemixOwner, PackageInstallService.OpenRemixRepo,
			"Select OpenRemix runtime zip (openremix-windows-x64.zip)",
			_packageInstallService.InstallOpenRemixPackageAsync,
			_packageInstallService.InstallOpenRemixFromLocalZipAsync,
			() => _installedPackagesService.GetRemixVersionAsync(),
			(source, version, name) => _installedPackagesService.SetRemixVersionAsync(source, version, name))));
		Packages.Add(new ReleasePackageViewModel(_githubService, _messenger, _installedPackagesService, () => ManualVanillaPath, new ReleasePackage(
			"OpenRemix shader API proxy",
			PackageInstallService.ProxyOwner, PackageInstallService.ProxyRepo,
			"Select shader API proxy zip (shaderapidx9-x64.zip)",
			_packageInstallService.InstallProxyPackageAsync,
			_packageInstallService.InstallProxyFromLocalZipAsync,
			() => _installedPackagesService.GetProxyVersionAsync(),
			(source, version, name) => _installedPackagesService.SetProxyVersionAsync(source, version, name))));
		Packages.Add(new ReleasePackageViewModel(_githubService, _messenger, _installedPackagesService, () => ManualVanillaPath, new ReleasePackage(
			"DXVK",
			PackageInstallService.DxvkOwner, PackageInstallService.DxvkRepo,
			"Select DXVK release archive (dxvk-*.tar.gz)",
			_packageInstallService.InstallDxvkPackageAsync,
			_packageInstallService.InstallDxvkFromLocalArchiveAsync,
			() => _installedPackagesService.GetDxvkVersionAsync(),
			(source, version, name) => _installedPackagesService.SetDxvkVersionAsync(source, version, name),
			HasNightly: false,
			LocalArchivePatterns: new[] { "*.tar.gz", "*.zip" })));

		// Initialize all packages
		_ = InitializePackages();

		RefreshInstallInfo();
	}

	private void RefreshInstallInfo()
	{
		// Refresh the install info

		VanillaInstallPath = GarrysModUtility.GetVanillaInstallFolder(ManualVanillaPath) ?? "Not found";
		VanillaInstallType = GarrysModUtility.GetInstallType(VanillaInstallPath);

		if (VanillaInstallType == "unknown") VanillaInstallType = "Not installed / not found";

		RtxInstallPath = GarrysModUtility.GetThisInstallFolder();
		RtxInstallType = GarrysModUtility.GetInstallType(RtxInstallPath);

		if (RtxInstallType == "unknown")
		{
			RtxInstallType = "There's no install here, create one!";
			GameVersionDate = "Unknown";
			//CreateInstallButton.Enabled = true;
			//UpdateInstallButton.Enabled = false;
		}
		else
		{
			// Get game version date from engine.dll signature
			GameVersionDate = GetEngineDllSignatureDate(RtxInstallPath);
			//CreateInstallButton.Enabled = false;
			//UpdateInstallButton.Enabled = true;
		}

		// Update visibility of the QuickInstallGroup
		//UpdateQuickInstallGroupVisibility();
	}

	private string GetEngineDllSignatureDate(string installPath)
	{
		try
		{
			// Try win64 folder first (64-bit), then fallback to bin folder (32-bit)
			string engineDllPath = Path.Combine(installPath, "bin", "win64", "engine.dll");
			if (!File.Exists(engineDllPath))
			{
				engineDllPath = Path.Combine(installPath, "bin", "engine.dll");
			}

			if (!File.Exists(engineDllPath))
			{
				return "Unknown (engine.dll not found)";
			}

			// Get the PE (Portable Executable) timestamp
			using var stream = new FileStream(engineDllPath, FileMode.Open, FileAccess.Read, FileShare.Read);
			using var reader = new BinaryReader(stream);

			// Read DOS header
			stream.Seek(0x3C, SeekOrigin.Begin);
			int peHeaderOffset = reader.ReadInt32();

			// Read PE header
			stream.Seek(peHeaderOffset + 8, SeekOrigin.Begin); // Skip PE signature (4 bytes) and Machine (2 bytes) and NumberOfSections (2 bytes)
			int timestamp = reader.ReadInt32();

			// Convert Unix timestamp to DateTime
			var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
			var signatureDate = epoch.AddSeconds(timestamp);

			return signatureDate.ToString("MMM d, yyyy");
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"Failed to read engine.dll signature: {ex.Message}");
			return "Unknown (read error)";
		}
	}

	private async Task InitializePackages()
	{
		foreach (var package in Packages)
		{
			await package.InitializeAsync();
		}
	}

	private async Task RefreshAllPackagesAsync()
	{
		foreach (var package in Packages)
		{
			await package.RefreshInstalledVersionAsync();
		}
	}


	[RelayCommand]
	private async Task UpdateInstall()
	{
		IsBusy = true;
		try
		{
			// Get vanilla and RTX install paths
			var vanillaPath = GarrysModUtility.GetVanillaInstallFolder(ManualVanillaPath);
			var rtxInstallPath = GarrysModUtility.GetThisInstallFolder();

			if (string.IsNullOrEmpty(vanillaPath) || !Directory.Exists(vanillaPath))
			{
				await Utilities.DialogUtility.ShowMessageAsync("Vanilla Install Not Found",
					"Could not find vanilla Garry's Mod installation. Please specify the location manually using the Browse button.");
				return;
			}

			var rtxInstallType = GarrysModUtility.GetInstallType(rtxInstallPath);
			if (rtxInstallType == "unknown")
			{
				await Utilities.DialogUtility.ShowMessageAsync("No RTX Install",
					"There is no RTX installation at this location. Use Quick Install to create one first.");
				return;
			}

			// Check for updates
			_messenger.Send(new ProgressReportMessage(new InstallProgressReport 
			{ 
				Message = "Checking for updates from vanilla installation...", 
				Percentage = 10 
			}));

			// Check if installation is downgraded to exclude bin folder
			bool isDowngraded = await _installedPackagesService.GetIsDowngradedAsync();

			var updates = await Task.Run(() => 
			{
				var allUpdates = new List<FileUpdateInfo>();
				
				// Check root directory (includes gmod.exe, hl2.exe, and bin folder if not downgraded)
				var rootUpdates = _garrysModUpdateService.CheckForUpdates(vanillaPath, rtxInstallPath, isDowngraded);
				allUpdates.AddRange(rootUpdates);
				
				// Check garrysmod folder
				var vanillaGmodPath = Path.Combine(vanillaPath, "garrysmod");
				var rtxGmodPath = Path.Combine(rtxInstallPath, "garrysmod");
				var gmodUpdates = _garrysModUpdateService.CheckForUpdates(vanillaGmodPath, rtxGmodPath, isDowngraded);
				allUpdates.AddRange(gmodUpdates);
				
				return allUpdates;
			});

			if (updates.Count == 0)
			{
				await Utilities.DialogUtility.ShowMessageAsync("No Updates Found",
					"Your RTX installation is already up to date with the vanilla installation.");
				return;
			}

			// Build summary message
			var newFiles = updates.Count(u => u.IsNew);
			// Check if any bin files or root executable are being updated (these require patch re-application)
			var binFilesUpdated = updates.Any(u => 
				u.RelativePath.StartsWith("bin", StringComparison.OrdinalIgnoreCase) ||
				u.RelativePath.Equals("gmod.exe", StringComparison.OrdinalIgnoreCase) ||
				u.RelativePath.Equals("hl2.exe", StringComparison.OrdinalIgnoreCase));

			// Show custom dialog with scrollable table
			var dialogViewModel = new UpdateConfirmationViewModel(updates, binFilesUpdated);
			var dialog = new Views.UpdateConfirmationWindow
			{
				DataContext = dialogViewModel
			};

			var mainWindow = App.GetMainWindow();
			if (mainWindow == null)
			{
				await Utilities.DialogUtility.ShowMessageAsync("Error",
					"Could not show update dialog: Main window not found.");
				return;
			}

			await dialog.ShowDialog(mainWindow);

			if (!dialog.Result)
			{
				_messenger.Send(new ProgressReportMessage(new InstallProgressReport 
				{ 
					Message = "Update cancelled by user", 
					Percentage = 0 
				}));
				return;
			}

			// Perform the update
			var progressHandler = new Progress<UpdateProgressReport>(report => 
				_messenger.Send(new ProgressReportMessage(new InstallProgressReport 
				{ 
					Message = report.Message, 
					Percentage = report.Percentage 
				})));

			await _garrysModUpdateService.PerformUpdateAsync(updates, progressHandler, rtxInstallPath);

			// OpenRemix's proxy needs no patches: the update put the game's new
			// shader API under it (shaderapidx9_orig.dll).
			bool openRemixProxy = await _installedPackagesService.GetProxyVersionAsync() != null;

			// If bin files were updated, re-apply patches
			if (binFilesUpdated && !openRemixProxy)
			{
				_messenger.Send(new ProgressReportMessage(new InstallProgressReport 
				{ 
					Message = "Binary files updated. Re-applying patches...", 
					Percentage = 0 
				}));

				// Get the currently installed patches
				var installedPatches = await _installedPackagesService.GetPatchesVersionAsync();
				if (installedPatches != null)
				{
					// Parse the source to extract owner and repo
					// Source format examples: "BlueAmulet/SourceRTXTweaks", "sambow23/SourceRTXTweaks (for garrys-mod-rtx-remixed)"
					var sourceBase = installedPatches.Source.Split('(')[0].Trim(); // Remove any suffix like "(for ...)"
					var parts = sourceBase.Split('/');
					
					if (parts.Length == 2 && !string.IsNullOrEmpty(installedPatches.Branch))
					{
						var owner = parts[0];
						var repo = parts[1];
						var branch = installedPatches.Branch; // Use the stored branch, not a hardcoded one
						
						var patchProgressHandler = new Progress<InstallProgressReport>(report => 
							_messenger.Send(new ProgressReportMessage(report)));

						await _patchingService.ApplyPatchesAsync(
							owner, 
							repo, 
							"applypatch.py", 
							rtxInstallPath, 
							patchProgressHandler, 
							branch);

						_messenger.Send(new ProgressReportMessage(new InstallProgressReport 
						{ 
							Message = $"Patches re-applied successfully! (branch: {branch})", 
							Percentage = 100 
						}));
					}
					else
					{
						await Utilities.DialogUtility.ShowMessageAsync("Warning",
							$"Binary files were updated, but could not automatically re-apply patches.\n\n" +
							$"Invalid patch source format: {installedPatches.Source}\n\n" +
							$"Please manually re-apply patches from the Binary Patches section.");
					}
				}
				else
				{
					await Utilities.DialogUtility.ShowMessageAsync("Notice",
						"Binary files were updated. No patches were previously installed, so no patches were applied.\n\n" +
						"If you need patches, please apply them manually from the Binary Patches section.");
				}
			}

			var successMessage = $"Successfully updated {updates.Count} item(s) from vanilla installation.";
			if (binFilesUpdated && !openRemixProxy)
			{
				successMessage += "\n\nBinary files were updated and patches were re-applied.";
			}

			await Utilities.DialogUtility.ShowMessageAsync("Update Complete", successMessage);
		}
		catch (Exception ex)
		{
			await Utilities.DialogUtility.ShowMessageAsync("Update Failed",
				$"An error occurred while updating:\n\n{ex.Message}");
		}
		finally
		{
			IsBusy = false;
		}
	}

	[RelayCommand]
	private async Task BrowseVanillaPathAsync()
	{
		var result = await Utilities.DialogUtility.ShowFolderPickerAsync("Select your vanilla Garry's Mod installation folder");
		if (!string.IsNullOrEmpty(result))
		{
			// Validate that it's actually a Garry's Mod installation
			var installType = GarrysModUtility.GetInstallType(result);
			if (installType != "unknown" && installType.StartsWith("gmod"))
			{
				ManualVanillaPath = result;
				RefreshInstallInfo(); // Refresh to show the new path
			}
			else
			{
				await Utilities.DialogUtility.ShowMessageAsync("Invalid Installation", 
					"The selected folder does not appear to be a valid Garry's Mod installation.\n\n" +
					"Please select the folder containing 'garrysmod' and 'gmod.exe' or 'hl2.exe'.");
			}
		}
	}

	[RelayCommand]
	private async Task CreateInstall()
	{
		IsBusy = true;

		// Use the utility to get the paths
		var vanillaPath = GarrysModUtility.GetVanillaInstallFolder(ManualVanillaPath);
		var newInstallPath = GarrysModUtility.GetThisInstallFolder();

		if (string.IsNullOrEmpty(vanillaPath))
		{
			await Utilities.DialogUtility.ShowMessageAsync("Vanilla Install Not Found", 
				"Could not find vanilla Garry's Mod installation. Please specify the location manually using the Browse button.");
			IsBusy = false;
			return;
		}

		// Set up progress reporting
		var progress = new Progress<InstallProgressReport>(report =>
		{
			_messenger.Send(new ProgressReportMessage(report));
		});

		try
		{
			await _garrysModInstallService.CreateNewGmodInstallAsync(vanillaPath, newInstallPath, progress);
			// TODO: Show a "Success!" dialog
		}
		catch (SymlinkFailedException)
		{
			// This is where you handle the specific error.
			// You would show a dialog asking the user if they want to retry as admin.
		}
		catch (Exception)
		{
			// Handle all other installation errors
		}
		finally
		{
			IsBusy = false;
		}
	}

	[RelayCommand]
	private async Task DowngradeGame()
	{
		// Show confirmation dialog with username input
		var confirmed = await Utilities.DialogUtility.ShowConfirmationAsync(
			"Downgrade?",
			"Downgrading the game improves stability at the cost of newer features.\n\n" +
			"You will be prompted for Steam credentials.\n\n" +
			"Do you want to continue?");

		if (!confirmed)
		{
			return;
		}

		// Show credentials dialog
		var credentialsViewModel = new SteamCredentialsViewModel();
		var credentialsDialog = new Views.SteamCredentialsWindow
		{
			DataContext = credentialsViewModel
		};

		var mainWindow = App.GetMainWindow();
		if (mainWindow == null)
		{
			await Utilities.DialogUtility.ShowMessageAsync("Error",
				"Could not show dialog: Main window not found.");
			return;
		}

		await credentialsDialog.ShowDialog(mainWindow);

		if (!credentialsDialog.Result || (!credentialsViewModel.UseQrCode && string.IsNullOrWhiteSpace(credentialsViewModel.Username)))
		{
			return;
		}

		IsBusy = true;

		try
		{
			var rtxInstallPath = GarrysModUtility.GetThisInstallFolder();
			var rtxInstallType = GarrysModUtility.GetInstallType(rtxInstallPath);

			if (rtxInstallType == "unknown")
			{
				await Utilities.DialogUtility.ShowMessageAsync("No RTX Install",
					"There is no RTX installation at this location. Please create one first.");
				return;
			}

			// Set up progress reporting
			var progress = new Progress<InstallProgressReport>(report =>
			{
				_messenger.Send(new ProgressReportMessage(report));
			});

			var authUi = new Services.DepotDownloaderAuthUi(_messenger);
			var downloadRequest = new DepotDownloadRequest
			{
				ManifestId = credentialsViewModel.ManifestId,
				Username = credentialsViewModel.Username,
				Password = credentialsViewModel.Password,
				UseQrCode = credentialsViewModel.UseQrCode,
				RememberPassword = credentialsViewModel.RememberPassword,
				SkipAppConfirmation = credentialsViewModel.SkipAppConfirmation
			};

			// Download the depot (Steam auth is handled in the launcher UI)
			string depotPath = await _depotDowngradeService.DownloadLegacyDepotAsync(
				downloadRequest,
				progress,
				authUi);

			// Apply the depot to the installation
			await _depotDowngradeService.ApplyDepotToInstallationAsync(depotPath, rtxInstallPath, progress);

			// Re-apply binary patches
			((IProgress<InstallProgressReport>)progress).Report(new InstallProgressReport 
			{ 
				Message = "Re-applying binary patches...", 
				Percentage = 50 
			});

			var patchesInfo = await _installedPackagesService.GetPatchesVersionAsync();
			if (patchesInfo != null && !string.IsNullOrEmpty(patchesInfo.Source))
			{
				// Parse owner/repo from source
				var sourceBase = patchesInfo.Source.Split('(')[0].Trim();
				var parts = sourceBase.Split('/');
				if (parts.Length == 2)
				{
					string patchOwner = parts[0];
					string patchRepo = parts[1];
					string patchBranch = patchesInfo.Branch ?? patchesInfo.Version ?? "master";
					string patchFile = "applypatch.py";

					await _patchingService.ApplyPatchesAsync(patchOwner, patchRepo, patchFile, rtxInstallPath, progress, patchBranch);
				}
			}

			// Re-install fixes package
			((IProgress<InstallProgressReport>)progress).Report(new InstallProgressReport 
			{ 
				Message = "Re-installing fixes package...", 
				Percentage = 60 
			});

			var fixesInfo = await _installedPackagesService.GetFixesVersionAsync();
			if (fixesInfo != null && !string.IsNullOrEmpty(fixesInfo.Source))
			{
				// Parse owner/repo from source, stripping any display suffix like "(Nightly)"
				var fixesSourceBase = fixesInfo.Source.Split('(')[0].Trim();
				var parts = fixesSourceBase.Split('/');
				if (parts.Length == 2)
				{
					string fixesOwner = parts[0];
					string fixesRepo = parts[1];

					var fixesReleases = await _githubService.FetchReleasesAsync(fixesOwner, fixesRepo);
					var latestFixes = fixesReleases.OrderByDescending(r => r.PublishedAt).FirstOrDefault();

					if (latestFixes != null)
					{
						await _packageInstallService.InstallStandardPackageAsync(latestFixes, rtxInstallPath, PackageInstallService.DefaultIgnorePatterns, progress);

						// Update version info
						await _installedPackagesService.SetFixesVersionAsync(
							fixesInfo.Source,
							latestFixes.TagName,
							latestFixes.Name ?? latestFixes.TagName);
					}
				}
			}

			// Re-install RTX Remix
			((IProgress<InstallProgressReport>)progress).Report(new InstallProgressReport 
			{ 
				Message = "Re-installing RTX Remix...", 
				Percentage = 80 
			});

			var remixInfo = await _installedPackagesService.GetRemixVersionAsync();
			if (remixInfo != null && !string.IsNullOrEmpty(remixInfo.Source))
			{
				// Parse owner/repo from source
				var remixSourceBase = remixInfo.Source.Split('(')[0].Trim();
				var parts = remixSourceBase.Split('/');
				if (parts.Length == 2)
				{
					string remixOwner = parts[0];
					string remixRepo = parts[1];

					var remixReleases = await _githubService.FetchReleasesAsync(remixOwner, remixRepo);
					bool openRemix = remixOwner == PackageInstallService.OpenRemixOwner && remixRepo == PackageInstallService.OpenRemixRepo;
					var latestRemix = openRemix
						? PackageInstallService.SelectRelease(remixReleases,
							remixInfo.Version == PackageInstallService.NightlyTag ? ReleaseChannel.Nightly : ReleaseChannel.Stable)
						: remixReleases.OrderByDescending(r => r.PublishedAt).FirstOrDefault();

					if (latestRemix != null)
					{
						if (openRemix)
							await _packageInstallService.InstallOpenRemixPackageAsync(latestRemix, rtxInstallPath, progress);
						else
							await _packageInstallService.InstallRemixPackageAsync(latestRemix, rtxInstallPath, progress);

						// Update version info
						await _installedPackagesService.SetRemixVersionAsync(
							remixInfo.Source,
							latestRemix.TagName,
							latestRemix.Name ?? latestRemix.TagName);
					}
				}
			}

			// The depot replaced bin, and with it OpenRemix's shader API proxy.
			var proxyInfo = await _installedPackagesService.GetProxyVersionAsync();
			if (proxyInfo != null)
			{
				var proxyReleases = await _githubService.FetchReleasesAsync(PackageInstallService.ProxyOwner, PackageInstallService.ProxyRepo);
				var proxyRelease = PackageInstallService.SelectRelease(proxyReleases,
					proxyInfo.Version == PackageInstallService.NightlyTag ? ReleaseChannel.Nightly : ReleaseChannel.Stable);
				if (proxyRelease != null)
				{
					await _packageInstallService.InstallProxyPackageAsync(proxyRelease, rtxInstallPath, progress);
					await _installedPackagesService.SetProxyVersionAsync(
						$"{PackageInstallService.ProxyOwner}/{PackageInstallService.ProxyRepo}",
						proxyRelease.TagName,
						proxyRelease.Name ?? proxyRelease.TagName);
				}
			}

			// Mark installation as downgraded and save depot path
			await _installedPackagesService.SetIsDowngradedAsync(true);
			var packages = await _installedPackagesService.GetInstalledPackagesAsync();
			packages.DowngradedDepotPath = depotPath;
			await _installedPackagesService.SaveAsync();

			((IProgress<InstallProgressReport>)progress).Report(new InstallProgressReport 
			{ 
				Message = "Downgrade complete!", 
				Percentage = 100 
			});

			await Utilities.DialogUtility.ShowMessageAsync("Downgrade Complete",
				"Garry's Mod has been successfully downgraded to the legacy version.\n\n" +
				"Binary patches, fixes, and RTX Remix have been re-applied.\n\n" +
				"A backup of your previous installation has been created.\n\n" +
				"NOTE: The 'Update Install from Vanilla' feature will not update engine binaries\n" +
				"to preserve the downgraded version.");
		}
		catch (Exception ex)
		{
			await Utilities.DialogUtility.ShowMessageAsync("Downgrade Failed",
				$"An error occurred during downgrade:\n\n{ex.Message}");
		}
		finally
		{
			IsBusy = false;
		}
	}
}

// ===================================================================
//      EXAMPLE IMPLEMENTATIONS OF SPECIFIC PACKAGE VIEWMODELS
// ===================================================================

/// <summary>
/// What a release-package card installs: a repository's releases (its rolling
/// "nightly" or the others), each with an installer, and where its installed
/// version is recorded.
/// </summary>
public record ReleasePackage(
	string Title,
	string Owner,
	string Repo,
	string LocalZipPrompt,
	Func<GitHubRelease, string, IProgress<InstallProgressReport>, Task> Install,
	Func<string, string, IProgress<InstallProgressReport>, Task> InstallFromLocalZip,
	Func<Task<InstalledPackageVersion?>> GetInstalledVersion,
	Func<string, string, string, Task> SetInstalledVersion,
	bool HasNightly = true,
	string[]? LocalArchivePatterns = null);

public partial class ReleasePackageViewModel : InstallablePackageViewModel
{
	private readonly IMessenger _messenger;
	private readonly ReleasePackage _package;
	private readonly Dictionary<string, ReleaseChannel> _sources;
	private readonly Func<string?> _getManualVanillaPath;

	public ReleasePackageViewModel(GitHubService githubService, IMessenger messenger, InstalledPackagesService installedPackagesService, Func<string?> getManualVanillaPath, ReleasePackage package)
		: base(githubService, installedPackagesService)
	{
		Title = package.Title;
		_getManualVanillaPath = getManualVanillaPath;
		_messenger = messenger;
		_package = package;
		_sources = new();
		if (package.HasNightly)
		{
			_sources.Add($"{package.Owner}/{package.Repo} (Nightly)", ReleaseChannel.Nightly);
		}
		_sources.Add($"{package.Owner}/{package.Repo} (Stable)", ReleaseChannel.Stable);
	}

	private string RepositoryName => $"{_package.Owner}/{_package.Repo}";

	protected override async Task LoadInstalledVersion()
	{
		SetInstalledVersionDisplay(await _package.GetInstalledVersion());
	}

	/// <summary>
	/// Shows the release name (the nightly's names its commit), not the tag.
	/// </summary>
	protected override void SetInstalledVersionDisplay(InstalledPackageVersion? version)
	{
		InstalledVersion = version?.ReleaseName;
		InstalledSource = version?.Source;
		HasInstalledVersion = version != null;
	}

	protected override Task LoadSources()
	{
		Sources.Clear();
		foreach (var sourceName in _sources.Keys)
		{
			Sources.Add(sourceName);
		}
		return Task.CompletedTask;
	}

	protected override async Task LoadReleases()
	{
		Releases.Clear();
		if (GitHubService == null || string.IsNullOrEmpty(SelectedSource) || !_sources.TryGetValue(SelectedSource, out var channel))
		{
			return;
		}

		IsBusy = true;
		try
		{
			var releases = await GitHubService.FetchReleasesAsync(_package.Owner, _package.Repo);
			bool IsNightly(GitHubRelease r) => string.Equals(r.TagName, PackageInstallService.NightlyTag, StringComparison.OrdinalIgnoreCase);
			var filtered = channel == ReleaseChannel.Nightly
				? releases.Where(IsNightly)
				: releases.Where(r => !IsNightly(r));
			foreach (var release in filtered.OrderByDescending(r => r.PublishedAt))
			{
				Releases.Add(release);
			}
			SelectedRelease = Releases.FirstOrDefault();
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"[{_package.Title}] Failed to load releases: {ex.Message}");
		}
		finally
		{
			IsBusy = false;
		}
	}

	protected override async Task Install()
	{
		if (SelectedRelease == null) return;
		var release = SelectedRelease;
		await RunInstallAsync((installDir, progress) => _package.Install(release, installDir, progress),
			RepositoryName, release.TagName, release.Name ?? release.TagName);
	}

	protected override async Task InstallFromLocalZip()
	{
		var zipFilter = new FilePickerFileType("Archives") { Patterns = _package.LocalArchivePatterns ?? new[] { "*.zip" } };
		var zipPath = await Utilities.DialogUtility.ShowFilePickerAsync(_package.LocalZipPrompt, zipFilter);
		if (string.IsNullOrEmpty(zipPath)) return;
		await RunInstallAsync((installDir, progress) => _package.InstallFromLocalZip(zipPath, installDir, progress),
			"Local zip", Path.GetFileName(zipPath), Path.GetFileName(zipPath));
	}

	private async Task RunInstallAsync(Func<string, IProgress<InstallProgressReport>, Task> install, string source, string version, string releaseName)
	{
		var installDir = GarrysModUtility.GetThisInstallFolder();
		IProgress<InstallProgressReport> progress = new Progress<InstallProgressReport>(report => _messenger.Send(new ProgressReportMessage(report)));
		if (string.IsNullOrEmpty(installDir) || !Directory.Exists(installDir))
		{
			progress.Report(new InstallProgressReport { Message = "ERROR: Could not find a valid RTX GMod installation directory.", Percentage = 100 });
			return;
		}
		// An installation made before the main branch shipped the 64-bit game
		// takes it from the Garry's Mod installation.
		if (!GarrysModUtility.Has64BitBinaries(installDir))
		{
			progress.Report(new InstallProgressReport { Message = "Adding the 64-bit game from the Garry's Mod installation...", Percentage = 0 });
			var vanillaDir = GarrysModUtility.GetVanillaInstallFolder(_getManualVanillaPath());
			bool added;
			try
			{
				added = await Task.Run(() => GarrysModUtility.Add64BitBinaries(vanillaDir, installDir));
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				progress.Report(new InstallProgressReport { Message = $"ERROR: Could not copy the 64-bit game into this installation: {ex.Message}", Percentage = 100 });
				return;
			}
			if (!added)
			{
				progress.Report(new InstallProgressReport { Message = "ERROR: Neither this installation nor Steam's Garry's Mod has the 64-bit game (gmod_win64.exe and bin/win64), which OpenRemix needs. Update Garry's Mod through Steam on the main branch.", Percentage = 100 });
				return;
			}
		}

		IsBusy = true;
		try
		{
			await install(installDir, progress);
			await _package.SetInstalledVersion(source, version, releaseName);
			await RefreshInstalledVersionAsync();
			_messenger.Send(new PackagesUpdatedMessage());
		}
		catch (Exception ex)
		{
			progress.Report(new InstallProgressReport { Message = $"ERROR: {ex.Message}", Percentage = 100 });
		}
		finally
		{
			IsBusy = false;
		}
	}
}

public partial class PatcherPackageViewModel : InstallablePackageViewModel
{
	private readonly PatchingService _patchingService;
	private readonly IMessenger _messenger;
	private readonly DepotDowngradeService _depotDowngradeService;
	private readonly GitHubService _githubService;
	private readonly PackageInstallService _installService;

	private readonly Dictionary<string, (string Owner, string Repo, string FilePath, string Branch)> _patchSources = new()
	{
		{ "BlueAmulet/SourceRTXTweaks", ("BlueAmulet", "SourceRTXTweaks", "applypatch.py", "master") },
		{ "sambow23/SourceRTXTweaks (for garrys-mod-rtx-remixed)", ("sambow23", "SourceRTXTweaks", "applypatch.py", "main") },
		{ "Xenthio/SourceRTXTweaks (test changes)", ("Xenthio", "SourceRTXTweaks", "applypatch.py", "main") },
    };

	public PatcherPackageViewModel(PatchingService patchingService, IMessenger messenger, InstalledPackagesService installedPackagesService, DepotDowngradeService depotDowngradeService, GitHubService githubService, PackageInstallService installService)
		: base(null, installedPackagesService) // It doesn't use GitHubService for releases, so we pass null.
	{
		Title = "Binary Patches";
		ButtonText = "Apply Patches";
		_patchingService = patchingService;
		_messenger = messenger;
		_depotDowngradeService = depotDowngradeService;
		_githubService = githubService;
		_installService = installService;
	}

	protected override async Task LoadInstalledVersion()
	{
		if (InstalledPackagesService == null) return;
		var version = await InstalledPackagesService.GetPatchesVersionAsync();
		SetInstalledVersionDisplay(version);
	}

	protected override Task LoadSources()
	{
		Sources.Clear();
		foreach (var sourceName in _patchSources.Keys)
		{
			Sources.Add(sourceName);
		}
		return Task.CompletedTask;
	}

	protected override Task LoadReleases()
	{
		Releases.Clear();
		return Task.CompletedTask; // Patches don't have releases.
	}

	protected override async Task Install()
	{
		if (string.IsNullOrEmpty(SelectedSource))
		{
			_messenger.Send(new ProgressReportMessage(new InstallProgressReport { Message = "ERROR: No patch source selected." }));
			return;
		}

		IsBusy = true;
		var progressHandler = new Progress<InstallProgressReport>(report => _messenger.Send(new ProgressReportMessage(report)));
		IProgress<InstallProgressReport> progress = progressHandler;

		try
		{
			var installDir = GarrysModUtility.GetThisInstallFolder();
			if (string.IsNullOrEmpty(installDir) || !Directory.Exists(installDir))
			{
				throw new DirectoryNotFoundException("Could not find a valid RTX GMod installation directory.");
			}

			// If installation is downgraded, restore original binaries first
			var packages = await InstalledPackagesService!.GetInstalledPackagesAsync();
			if (packages.IsDowngraded && !string.IsNullOrEmpty(packages.DowngradedDepotPath))
			{
				progress.Report(new InstallProgressReport
				{
					Message = "Restoring original binaries before patching...",
					Percentage = 10
				});

				await _depotDowngradeService.RestoreBinariesFromDepotAsync(
					packages.DowngradedDepotPath,
					installDir,
					progress);

				// Reinstall RTX Remix since bin folder restoration wipes it out
				var remixInfo = await InstalledPackagesService.GetRemixVersionAsync();
				if (remixInfo != null && !string.IsNullOrEmpty(remixInfo.Source))
				{
					progress.Report(new InstallProgressReport
					{
						Message = "Reinstalling RTX Remix after binary restoration...",
						Percentage = 30
					});

					var remixSourceBase = remixInfo.Source.Split('(')[0].Trim();
					var parts = remixSourceBase.Split('/');
					if (parts.Length == 2)
					{
						var remixReleases = await _githubService.FetchReleasesAsync(parts[0], parts[1]);
						var latestRemix = remixReleases.OrderByDescending(r => r.PublishedAt).FirstOrDefault();

						if (latestRemix != null)
						{
							var remixProgress = new Progress<InstallProgressReport>(report =>
							{
								progress.Report(new InstallProgressReport
								{
									Message = report.Message,
									Percentage = 30 + (int)(report.Percentage * 0.2)
								});
							});

							await _installService.InstallRemixPackageAsync(latestRemix, installDir, remixProgress);
						}
					}
				}
			}

			var sourceInfo = _patchSources[SelectedSource];
			await _patchingService.ApplyPatchesAsync(sourceInfo.Owner, sourceInfo.Repo, sourceInfo.FilePath, installDir, progress, sourceInfo.Branch);

			// Save installed version
			if (InstalledPackagesService != null)
			{
				await InstalledPackagesService.SetPatchesVersionAsync(SelectedSource, sourceInfo.Branch);
				await RefreshInstalledVersionAsync();
				
				// Notify other views that packages were updated
				_messenger.Send(new PackagesUpdatedMessage());
			}
		}
		catch (Exception ex)
		{
			progress.Report(new InstallProgressReport { Message = $"FATAL ERROR: {ex.Message}", Percentage = 100 });
		}
		finally
		{
			IsBusy = false;
		}
	}

	protected override async Task InstallFromLocalZip()
	{
		var zipFilter = new FilePickerFileType("Zip files") { Patterns = new[] { "*.zip" } };
		var zipPath = await Utilities.DialogUtility.ShowFilePickerAsync("Select binary patches zip (must contain applypatch.py)", zipFilter);
		if (string.IsNullOrEmpty(zipPath)) return;

		IsBusy = true;
		var progressHandler = new Progress<InstallProgressReport>(report => _messenger.Send(new ProgressReportMessage(report)));
		IProgress<InstallProgressReport> progress = progressHandler;

		try
		{
			var installDir = GarrysModUtility.GetThisInstallFolder();
			if (string.IsNullOrEmpty(installDir) || !Directory.Exists(installDir))
			{
				throw new DirectoryNotFoundException("Could not find a valid RTX GMod installation directory.");
			}

			// If installation is downgraded, restore original binaries first
			var packages = await InstalledPackagesService!.GetInstalledPackagesAsync();
			if (packages.IsDowngraded && !string.IsNullOrEmpty(packages.DowngradedDepotPath))
			{
				progress.Report(new InstallProgressReport
				{
					Message = "Restoring original binaries before patching...",
					Percentage = 10
				});

				await _depotDowngradeService.RestoreBinariesFromDepotAsync(
					packages.DowngradedDepotPath,
					installDir,
					progress);

				// Reinstall RTX Remix since bin folder restoration wipes it out
				var remixInfo = await InstalledPackagesService.GetRemixVersionAsync();
				if (remixInfo != null && !string.IsNullOrEmpty(remixInfo.Source))
				{
					progress.Report(new InstallProgressReport
					{
						Message = "Reinstalling RTX Remix after binary restoration...",
						Percentage = 30
					});

					var remixSourceBase = remixInfo.Source.Split('(')[0].Trim();
					var parts = remixSourceBase.Split('/');
					if (parts.Length == 2)
					{
						var remixReleases = await _githubService.FetchReleasesAsync(parts[0], parts[1]);
						var latestRemix = remixReleases.OrderByDescending(r => r.PublishedAt).FirstOrDefault();

						if (latestRemix != null)
						{
							var remixProgress = new Progress<InstallProgressReport>(report =>
							{
								progress.Report(new InstallProgressReport
								{
									Message = report.Message,
									Percentage = 30 + (int)(report.Percentage * 0.2)
								});
							});

							await _installService.InstallRemixPackageAsync(latestRemix, installDir, remixProgress);
						}
					}
				}
			}

			await _patchingService.ApplyPatchesFromLocalZipAsync(zipPath, installDir, progress);

			// Save installed version
			if (InstalledPackagesService != null)
			{
				await InstalledPackagesService.SetPatchesVersionAsync("Local zip", Path.GetFileName(zipPath));
				await RefreshInstalledVersionAsync();
				_messenger.Send(new PackagesUpdatedMessage());
			}
		}
		catch (Exception ex)
		{
			progress.Report(new InstallProgressReport { Message = $"FATAL ERROR: {ex.Message}", Percentage = 100 });
		}
		finally
		{
			IsBusy = false;
		}
	}
}

public partial class FixesPackageViewModel : InstallablePackageViewModel
{
	private readonly PackageInstallService _installService;
	private readonly PatchingService _patchingService;
	private readonly IMessenger _messenger;
	private readonly Func<string?> _getManualVanillaPath;
	private readonly DepotDowngradeService _depotDowngradeService;
	private readonly InstalledPackagesService _installedPackagesService;
	
	// --- 1. Add your sources dictionary ---
	private readonly Dictionary<string, (string Owner, string Repo, string InstallType, bool IsNightly)> _packageSources = new()
	{
		{ "Xenthio/garrys-mod-rtx-remixed (Stable)", ("Xenthio", "garrys-mod-rtx-remixed", "Any", false) },
		{ "Xenthio/garrys-mod-rtx-remixed (Nightly)", ("Xenthio", "garrys-mod-rtx-remixed", "Any", true) }
	};

	// Mapping of fixes package sources to their required binary patches
	private readonly Dictionary<string, (string PatchSource, string Owner, string Repo, string FilePath, string Branch)> _requiredPatches = new()
	{
		{ "Xenthio/garrys-mod-rtx-remixed (Stable)", ("sambow23/SourceRTXTweaks (for garrys-mod-rtx-remixed)", "sambow23", "SourceRTXTweaks", "applypatch.py", "main") },
		{ "Xenthio/garrys-mod-rtx-remixed (Nightly)", ("sambow23/SourceRTXTweaks (for garrys-mod-rtx-remixed)", "sambow23", "SourceRTXTweaks", "applypatch.py", "main") }
	};

	public FixesPackageViewModel(GitHubService githubService, PackageInstallService installService, IMessenger messenger, InstalledPackagesService installedPackagesService, PatchingService patchingService, Func<string?> getManualVanillaPath, DepotDowngradeService depotDowngradeService)
		: base(githubService, installedPackagesService)
	{
		Title = "Fixes Package";
		_installService = installService;
		_messenger = messenger;
		_patchingService = patchingService;
		_getManualVanillaPath = getManualVanillaPath;
		_depotDowngradeService = depotDowngradeService;
		_installedPackagesService = installedPackagesService;
	}

	protected override async Task LoadInstalledVersion()
	{
		if (InstalledPackagesService == null) return;
		var version = await InstalledPackagesService.GetFixesVersionAsync();
		SetInstalledVersionDisplay(version);
	}

	protected override void SetInstalledVersionDisplay(InstalledPackageVersion? version)
	{
		if (version != null)
		{
			InstalledVersion = GetInstalledFixesDisplay(version);
			InstalledSource = version.Source;
			HasInstalledVersion = true;
		}
		else
		{
			InstalledVersion = null;
			InstalledSource = null;
			HasInstalledVersion = false;
		}
	}

	// --- 2. Implement LoadSources ---
	protected override Task LoadSources()
	{
		Sources.Clear();
		foreach (var sourceName in _packageSources.Keys)
		{
			Sources.Add(sourceName);
		}
		return Task.CompletedTask;
	}

	// --- 3. Implement LoadReleases ---
	protected override async Task LoadReleases()
	{
		if (GitHubService == null || string.IsNullOrEmpty(SelectedSource) || !_packageSources.TryGetValue(SelectedSource, out var sourceInfo))
		{
			Releases.Clear();
			return;
		}

		IsBusy = true;
		Releases.Clear();
		try
		{
			var releases = await GitHubService.FetchReleasesAsync(sourceInfo.Owner, sourceInfo.Repo);
			
			// Filter releases based on whether we want nightly or stable
			var filteredReleases = sourceInfo.IsNightly
				? releases.Where(r => r.Prerelease && r.TagName == "nightly")
				: releases.Where(r => !r.Prerelease || r.TagName != "nightly");
			
			foreach (var release in filteredReleases.OrderByDescending(r => r.PublishedAt))
			{
				Releases.Add(release);
			}
			SelectedRelease = Releases.FirstOrDefault();
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"[Fixes] Failed to load releases: {ex.Message}");
		}
		finally
		{
			IsBusy = false;
		}
	}

	protected override async Task Install()
	{
		if (SelectedRelease == null || SelectedSource == null) return;

		var installDir = GarrysModUtility.GetThisInstallFolder();
		if (string.IsNullOrEmpty(installDir) || !Directory.Exists(installDir))
		{
			_messenger.Send(new ProgressReportMessage(new InstallProgressReport 
			{ 
				Message = "ERROR: Could not find a valid RTX GMod installation directory.", 
				Percentage = 100 
			}));
			return;
		}

		// Check if we're switching from a different fixes package
		string? previousFixesSource = null;
		string? previousPatchBranch = null;
		bool needsPatches = false;
		bool needsBinaryRestore = false;
		
		if (InstalledPackagesService != null)
		{
			var previousVersion = await InstalledPackagesService.GetFixesVersionAsync();
			var previousPatchesVersion = await InstalledPackagesService.GetPatchesVersionAsync();
			
			if (previousVersion != null)
			{
				previousFixesSource = previousVersion.Source;
				previousPatchBranch = previousPatchesVersion?.Branch;
				
				// Check if we're switching to a different fixes package that needs different patches
				if (previousFixesSource != SelectedSource && _requiredPatches.ContainsKey(SelectedSource))
				{
					needsPatches = true;
					
					// Check if we need to restore binaries (switching to different patch branch)
					if (_requiredPatches.TryGetValue(SelectedSource, out var newPatchInfo) && 
					    !string.IsNullOrEmpty(previousPatchBranch) && 
					    previousPatchBranch != newPatchInfo.Branch)
					{
						needsBinaryRestore = true;
					}
				}
			}
			else if (_requiredPatches.ContainsKey(SelectedSource))
			{
				// First time installing fixes - patches will be needed but no restore needed
				needsPatches = true;
			}
		}

		// Check for existing rtx.conf and prompt for backup
		if (RemixUtility.RtxConfigExists(installDir))
		{
			var shouldBackup = await Utilities.DialogUtility.ShowConfirmationAsync(
				"RTX Config Found",
				"An existing rtx.conf file was detected. Would you like to back it up before installing?\n\n" +
				"The backup will be saved as rtx.conf.backup_[timestamp]");

			if (shouldBackup)
			{
				var backupPath = RemixUtility.BackupRtxConfig(installDir);
				if (backupPath != null)
				{
					_messenger.Send(new ProgressReportMessage(new InstallProgressReport 
					{ 
						Message = $"Backed up rtx.conf to {Path.GetFileName(backupPath)}", 
						Percentage = 5 
					}));
				}
			}
		}

		IsBusy = true;

		var progressHandler = new Progress<InstallProgressReport>(report => _messenger.Send(new ProgressReportMessage(report)));
		IProgress<InstallProgressReport> progress = progressHandler;
		try
		{
			// Install fixes package (takes 0-80%)
			var fixesProgress = new Progress<InstallProgressReport>(report =>
			{
				progress.Report(new InstallProgressReport 
				{ 
					Message = report.Message, 
					Percentage = (int)(report.Percentage * 0.8) 
				});
			});
			await _installService.InstallStandardPackageAsync(SelectedRelease, installDir, PackageInstallService.DefaultIgnorePatterns, fixesProgress);

			// Save installed version
			if (InstalledPackagesService != null)
			{
				await InstalledPackagesService.SetFixesVersionAsync(
					SelectedSource,
					SelectedRelease.TagName,
					GetFixesReleaseDisplayName(SelectedRelease));
				await RefreshInstalledVersionAsync();
			}

			// Auto-apply required patches if needed (takes 80-100%)
			if (needsPatches && _requiredPatches.TryGetValue(SelectedSource, out var patchInfo))
			{
				// Restore original binaries before patching if switching between different patch branches
				if (needsBinaryRestore)
				{
					progress.Report(new InstallProgressReport 
					{ 
						Message = "Restoring original binaries before applying new patches...", 
						Percentage = 80 
					});

					// Check if installation is downgraded
					var packages = await _installedPackagesService.GetInstalledPackagesAsync();
					if (packages.IsDowngraded && !string.IsNullOrEmpty(packages.DowngradedDepotPath))
					{
						// Restore from downgraded depot
						var restoreProgress = new Progress<InstallProgressReport>(report =>
						{
							progress.Report(new InstallProgressReport 
							{ 
								Message = report.Message, 
								Percentage = 80 + (int)(report.Percentage * 0.02) 
							});
						});

						await _depotDowngradeService.RestoreBinariesFromDepotAsync(
							packages.DowngradedDepotPath,
							installDir,
							restoreProgress);

						var remixInfo = await _installedPackagesService.GetRemixVersionAsync();
						if (remixInfo != null && !string.IsNullOrEmpty(remixInfo.Source))
						{
							progress.Report(new InstallProgressReport 
							{ 
								Message = "Reinstalling RTX Remix after binary restoration...", 
								Percentage = 82 
							});

							var remixSourceBase = remixInfo.Source.Split('(')[0].Trim();
							var parts = remixSourceBase.Split('/');
							if (parts.Length == 2)
							{
								var remixReleases = await GitHubService!.FetchReleasesAsync(parts[0], parts[1]);
								var latestRemix = remixReleases.OrderByDescending(r => r.PublishedAt).FirstOrDefault();

								if (latestRemix != null)
								{
									var remixProgress = new Progress<InstallProgressReport>(report =>
									{
										progress.Report(new InstallProgressReport 
										{ 
											Message = report.Message, 
											Percentage = 82 + (int)(report.Percentage * 0.03) 
										});
									});

									await _installService.InstallRemixPackageAsync(latestRemix, installDir, remixProgress);
								}
							}
						}
					}
					else
					{
						// Restore from vanilla
						await Task.Run(() =>
						{
							var restoreProgress = new Progress<InstallProgressReport>(report =>
							{
								progress.Report(new InstallProgressReport 
								{ 
									Message = report.Message, 
									Percentage = 80 + (int)(report.Percentage * 0.05) 
								});
							});

							BinaryRestorationUtility.RestoreOriginalBinaries(installDir, restoreProgress, _getManualVanillaPath());
						});
					}
				}

				progress.Report(new InstallProgressReport 
				{ 
					Message = $"Applying required binary patches for {SelectedSource}...", 
					Percentage = needsBinaryRestore ? 85 : 80
				});

				var patchProgress = new Progress<InstallProgressReport>(report =>
				{
					int basePercentage = needsBinaryRestore ? 85 : 80;
					int range = needsBinaryRestore ? 15 : 20;
					progress.Report(new InstallProgressReport 
					{ 
						Message = report.Message, 
						Percentage = basePercentage + (int)(report.Percentage * (range / 100.0)) 
					});
				});

				await _patchingService.ApplyPatchesAsync(
					patchInfo.Owner, 
					patchInfo.Repo, 
					patchInfo.FilePath, 
					installDir, 
					patchProgress, 
					patchInfo.Branch);

				// Save patches version
				if (InstalledPackagesService != null)
				{
					await InstalledPackagesService.SetPatchesVersionAsync(patchInfo.PatchSource, patchInfo.Branch);
				}

				progress.Report(new InstallProgressReport 
				{ 
					Message = "Fixes package and patches installed successfully!", 
					Percentage = 100 
				});
			}
			else
			{
				progress.Report(new InstallProgressReport 
				{ 
					Message = "Fixes package installed successfully!", 
					Percentage = 100 
				});
			}
			
			// Notify other views that packages were updated
			_messenger.Send(new PackagesUpdatedMessage());
		}
		catch (Exception ex)
		{
			progress.Report(new InstallProgressReport { Message = $"ERROR: {ex.Message}", Percentage = 100 });
		}
		finally
		{
			IsBusy = false;
		}
	}

	protected override async Task InstallFromLocalZip()
	{
		var zipFilter = new FilePickerFileType("Zip files") { Patterns = new[] { "*.zip" } };
		var zipPath = await Utilities.DialogUtility.ShowFilePickerAsync("Select fixes package zip", zipFilter);
		if (string.IsNullOrEmpty(zipPath)) return;

		var installDir = GarrysModUtility.GetThisInstallFolder();
		if (string.IsNullOrEmpty(installDir) || !Directory.Exists(installDir))
		{
			_messenger.Send(new ProgressReportMessage(new InstallProgressReport 
			{ 
				Message = "ERROR: Could not find a valid RTX GMod installation directory.", 
				Percentage = 100 
			}));
			return;
		}

		// Check for existing rtx.conf and prompt for backup
		if (RemixUtility.RtxConfigExists(installDir))
		{
			var shouldBackup = await Utilities.DialogUtility.ShowConfirmationAsync(
				"RTX Config Found",
				"An existing rtx.conf file was detected. Would you like to back it up before installing?\n\n" +
				"The backup will be saved as rtx.conf.backup_[timestamp]");

			if (shouldBackup)
			{
				var backupPath = RemixUtility.BackupRtxConfig(installDir);
				if (backupPath != null)
				{
					_messenger.Send(new ProgressReportMessage(new InstallProgressReport 
					{ 
						Message = $"Backed up rtx.conf to {Path.GetFileName(backupPath)}", 
						Percentage = 5 
					}));
				}
			}
		}

		IsBusy = true;
		var progressHandler = new Progress<InstallProgressReport>(report => _messenger.Send(new ProgressReportMessage(report)));
		IProgress<InstallProgressReport> progress = progressHandler;

		try
		{
			// Install fixes package from local zip (takes 0-80%)
			var fixesProgress = new Progress<InstallProgressReport>(report =>
			{
				progress.Report(new InstallProgressReport 
				{ 
					Message = report.Message, 
					Percentage = (int)(report.Percentage * 0.8) 
				});
			});
			await _installService.InstallStandardFromLocalZipAsync(zipPath, installDir, PackageInstallService.DefaultIgnorePatterns, fixesProgress);

			// Save installed version
			if (InstalledPackagesService != null)
			{
				await InstalledPackagesService.SetFixesVersionAsync(
					"Local zip",
					Path.GetFileName(zipPath),
					Path.GetFileName(zipPath));
				await RefreshInstalledVersionAsync();
			}

			progress.Report(new InstallProgressReport 
			{ 
				Message = "Fixes package installed successfully from local zip!", 
				Percentage = 100 
			});

			_messenger.Send(new PackagesUpdatedMessage());
		}
		catch (Exception ex)
		{
			progress.Report(new InstallProgressReport { Message = $"ERROR: {ex.Message}", Percentage = 100 });
		}
		finally
		{
			IsBusy = false;
		}
	}

	private static string GetInstalledFixesDisplay(InstalledPackageVersion version)
	{
		var nightlyIdentifier = ExtractNightlyIdentifier(version.ReleaseName);
		if (!string.IsNullOrWhiteSpace(nightlyIdentifier))
		{
			return nightlyIdentifier;
		}

		if (!string.IsNullOrWhiteSpace(version.ReleaseName))
		{
			return version.ReleaseName;
		}

		nightlyIdentifier = ExtractNightlyIdentifier(version.Version);
		if (!string.IsNullOrWhiteSpace(nightlyIdentifier))
		{
			return nightlyIdentifier;
		}

		return version.Version;
	}

	private static string GetFixesReleaseDisplayName(GitHubRelease release)
	{
		if (release.Prerelease || string.Equals(release.TagName, "nightly", StringComparison.OrdinalIgnoreCase))
		{
			string[] patterns = { "-gmod.zip", "-release.zip", ".zip" };
			foreach (var pattern in patterns)
			{
				var asset = release.Assets.FirstOrDefault(a => a.Name.EndsWith(pattern, StringComparison.OrdinalIgnoreCase) && !a.Name.Contains("-symbols"));
				if (asset != null)
				{
					return Path.GetFileNameWithoutExtension(asset.Name);
				}
			}
		}

		return release.Name ?? release.TagName;
	}

	private static string? ExtractNightlyIdentifier(string? value)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return null;
		}

		var fileName = Path.GetFileNameWithoutExtension(value);
		const string marker = "-nightly-";
		var markerIndex = fileName.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
		if (markerIndex >= 0)
		{
			return fileName.Substring(markerIndex + 1);
		}

		if (fileName.StartsWith("nightly-", StringComparison.OrdinalIgnoreCase))
		{
			return fileName;
		}

		return null;
	}
}
