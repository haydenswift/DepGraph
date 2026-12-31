import { useEffect, useState } from "react";
import {
	getPrivacy,
	type PrivacySettings,
	type PrivacyStatus,
	refreshOsv,
	savePrivacy,
} from "../../../privacy";
import styles from "./PrivacyView.module.css";

const advisorySettings = {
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
} satisfies Record<
	"osvLookupEnabled" | "osvDownloadEnabled",
	{ title: string; description: string }
>;

const advisorySettingKeys = Object.keys(advisorySettings) as Array<
	keyof typeof advisorySettings
>;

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
							<div className={styles.settings}>
								{advisorySettingKeys.map((key) => (
									<label className={styles.setting} key={key}>
										<span className={styles.settingCopy}>
											<strong>{advisorySettings[key].title}</strong>
											<span>{advisorySettings[key].description}</span>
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
					<section className={styles.group} aria-labelledby="paths-title">
						<div className={styles.groupHeading}>
							<h3 id="paths-title">Dependency paths</h3>
							<p>
								Keep this in mind when inspecting why a package is included.
							</p>
						</div>
						<p className={styles.information}>
							<code>dotnet nuget why</code> can evaluate project code, access
							files, and contact configured NuGet sources. These settings do not
							restrict it; use only trusted repositories.
						</p>
					</section>
				</>
			)}
		</section>
	);
}
