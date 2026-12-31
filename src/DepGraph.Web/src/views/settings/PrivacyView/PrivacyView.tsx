import { useEffect, useState } from "react";
import {
	getPrivacy,
	type PrivacySettings,
	type PrivacyStatus,
	refreshOsv,
	savePrivacy,
} from "../../../privacy";
import styles from "./PrivacyView.module.css";

const settings = {
	osvLookupEnabled: {
		title: "Local advisory lookups",
		description:
			"Check packages against the local OSV dataset. Package names and versions are not sent to OSV.",
	},
	osvDownloadEnabled: {
		title: "Manual dataset downloads",
		description:
			"Disabled by default. Allow downloads when you request them; the source can see your IP address and connection metadata.",
	},
	resolutionSnapshotsEnabled: {
		title: "Write resolution snapshots",
		description:
			"Save successful and failed restore snapshots during analysis. Disabling this leaves existing snapshots unchanged; they may become stale.",
	},
	externalNugetCacheEnabled: {
		title: "Allow external NuGet cache access",
		description:
			"Allow remediation to read explicitly supplied package caches outside this repository.",
	},
	mcpDependencyPathsEnabled: {
		title: "Dependency paths",
		description: "Allow the MCP tool to run dotnet nuget why.",
	},
	mcpAdvisoryLookupEnabled: {
		title: "Advisory lookup",
		description: "Allow the MCP tool to query the local OSV dataset.",
	},
	mcpResolutionComparisonEnabled: {
		title: "Resolution comparison",
		description: "Allow the MCP tool to compare saved snapshots.",
	},
	mcpShippingInspectionEnabled: {
		title: "Shipping inspection",
		description: "Allow the MCP tool to inspect existing publish artifacts.",
	},
	mcpRemediationEnabled: {
		title: "Remediation candidates",
		description:
			"Allow the MCP tool to analyze supplied snapshots and package cache metadata. Local advisory lookups must also be enabled.",
	},
} satisfies Record<
	keyof PrivacySettings,
	{ title: string; description: string }
>;

const advisorySettingKeys = ["osvLookupEnabled", "osvDownloadEnabled"] as const;
const mcpSettingKeys = [
	"mcpDependencyPathsEnabled",
	"mcpAdvisoryLookupEnabled",
	"mcpResolutionComparisonEnabled",
	"mcpShippingInspectionEnabled",
	"mcpRemediationEnabled",
] as const;

export function PrivacyView() {
	const token = document
		.querySelector('meta[name="depgraph-token"]')
		?.getAttribute("content");
	const [status, setStatus] = useState<PrivacyStatus | null>(null);
	const [draft, setDraft] = useState<PrivacySettings | null>(null);
	const [busy, setBusy] = useState(false);
	const [message, setMessage] = useState("");
	const [error, setError] = useState("");

	useEffect(() => {
		if (!token) return;
		const controller = new AbortController();
		getPrivacy(token, controller.signal)
			.then((result) => {
				setStatus(result);
				setDraft(result.settings);
			})
			.catch((cause: unknown) => {
				if (!controller.signal.aborted)
					setError(
						cause instanceof Error ? cause.message : "Could not load settings.",
					);
			});
		return () => controller.abort();
	}, [token]);

	async function save() {
		if (!token || !draft) return;
		setBusy(true);
		setError("");
		setMessage("");
		try {
			const result = await savePrivacy(token, draft);
			setStatus(result);
			setDraft(result.settings);
			setMessage("Privacy settings saved.");
		} catch (cause) {
			setError(
				cause instanceof Error ? cause.message : "Could not save settings.",
			);
		} finally {
			setBusy(false);
		}
	}

	async function refresh() {
		if (!token || !status?.settings.osvDownloadEnabled) return;
		if (
			!window.confirm(
				"Download the NuGet advisory dataset from osv-vulnerabilities.storage.googleapis.com? " +
					"No package names, versions, repository paths or source files are sent. " +
					"The source can see your IP address and connection metadata.",
			)
		)
			return;
		setBusy(true);
		setError("");
		setMessage("");
		try {
			const result = await refreshOsv(token);
			setStatus(result);
			setMessage(
				"OSV dataset downloaded. Run analysis again to update graph findings.",
			);
		} catch (cause) {
			setError(
				cause instanceof Error
					? cause.message
					: "Could not refresh the dataset.",
			);
		} finally {
			setBusy(false);
		}
	}

	const dirty =
		!!draft &&
		!!status &&
		(Object.keys(draft) as Array<keyof PrivacySettings>).some(
			(key) => draft[key] !== status.settings[key],
		);

	function renderSettings(keys: readonly (keyof PrivacySettings)[]) {
		if (!draft) return null;
		return (
			<div className={styles.settings}>
				{keys.map((key) => (
					<label className={styles.setting} key={key}>
						<span className={styles.settingCopy}>
							<strong>{settings[key].title}</strong>
							<span>{settings[key].description}</span>
						</span>
						<input
							type="checkbox"
							checked={draft[key]}
							disabled={busy}
							onChange={(event) => {
								setDraft({ ...draft, [key]: event.target.checked });
								setMessage("");
							}}
						/>
					</label>
				))}
			</div>
		);
	}

	return (
		<section className={styles.privacy} aria-labelledby="privacy-title">
			<header className={styles.pageHeader}>
				<div>
					<h2 id="privacy-title">Privacy &amp; sources</h2>
					<p>
						Manage how this repository uses local data and external sources.
					</p>
				</div>
				{draft && status && (
					<button
						type="button"
						className={styles.saveButton}
						disabled={busy || !dirty}
						onClick={() => void save()}
					>
						Save settings
					</button>
				)}
			</header>
			{!token ? (
				<p className={styles.notice}>
					Settings require the local dashboard service. Run{" "}
					<code>depgraph serve</code>.
				</p>
			) : (
				<>
					<p className={styles.scope}>
						These are user-controlled repository settings, not
						administrator-enforced policy.
					</p>
					{message && (
						<p role="status" className={styles.message}>
							{message}
						</p>
					)}
					{error && (
						<p role="alert" className={styles.error}>
							{error}
						</p>
					)}
					{!status && !error && (
						<p role="status" className={styles.notice}>
							Loading privacy settings…
						</p>
					)}
					{draft && status && (
						<section
							className={styles.group}
							aria-labelledby="advisories-title"
						>
							<div className={styles.groupHeading}>
								<h3 id="advisories-title">OSV NuGet advisories</h3>
								<p>
									Control local vulnerability lookups and access to the advisory
									dataset.
								</p>
							</div>
							{renderSettings(advisorySettingKeys)}
							<div className={styles.dataset}>
								<div>
									<h4>Local dataset</h4>
									<p>
										{status.datasetAvailable
											? `Last updated: ${status.datasetUpdatedAt ?? "unknown"}.`
											: "No local OSV dataset is available."}{" "}
										The local file time does not guarantee source freshness.
									</p>
									<p className={styles.source}>
										Source:{" "}
										<code>
											https://osv-vulnerabilities.storage.googleapis.com/NuGet/all.zip
										</code>
									</p>
									{dirty && <p>Save your changes before downloading.</p>}
									{!dirty && !status.settings.osvDownloadEnabled && (
										<p>
											Enable manual dataset downloads to download or refresh.
										</p>
									)}
								</div>
								<button
									type="button"
									disabled={
										busy || dirty || !status.settings.osvDownloadEnabled
									}
									onClick={() => void refresh()}
								>
									Download / refresh dataset
								</button>
							</div>
						</section>
					)}
					{draft && status && (
						<>
							<section
								className={styles.group}
								aria-labelledby="snapshots-title"
							>
								<div className={styles.groupHeading}>
									<h3 id="snapshots-title">Resolution snapshots</h3>
									<p>Control the restore evidence saved during analysis.</p>
								</div>
								<div>
									{renderSettings(["resolutionSnapshotsEnabled"])}
									<p className={styles.information}>
										Snapshots can contain sensitive paths and diagnostics.
										Comparison and remediation require saved snapshots. Other
										analysis reports and package skills are still written.
									</p>
								</div>
							</section>
							<section className={styles.group} aria-labelledby="cache-title">
								<div className={styles.groupHeading}>
									<h3 id="cache-title">NuGet package cache</h3>
									<p>Control remediation access outside this repository.</p>
								</div>
								{renderSettings(["externalNugetCacheEnabled"])}
							</section>
							<section className={styles.group} aria-labelledby="mcp-title">
								<div className={styles.groupHeading}>
									<h3 id="mcp-title">MCP tools</h3>
									<p>Allow individual tools to be called by MCP clients.</p>
								</div>
								<div>
									{renderSettings(mcpSettingKeys)}
									<p className={styles.information}>
										MCP clients may send tool results to their configured model
										provider. Review host permissions and results before
										sharing. Disabling a tool does not prevent other programs
										from accessing the same files or commands.
									</p>
								</div>
							</section>
						</>
					)}
					<section className={styles.group} aria-labelledby="paths-title">
						<div className={styles.groupHeading}>
							<h3 id="paths-title">Dependency paths</h3>
							<p>
								Keep this in mind when inspecting why a package is included.
							</p>
						</div>
						<p className={styles.information}>
							Analysis runs restore; the dependency paths MCP tool runs{" "}
							<code>dotnet nuget why</code>. Both can evaluate project code,
							access files, and contact configured NuGet sources. MCP controls
							do not restrict analysis or sandbox these commands. Use only
							trusted repositories.
						</p>
					</section>
				</>
			)}
		</section>
	);
}
