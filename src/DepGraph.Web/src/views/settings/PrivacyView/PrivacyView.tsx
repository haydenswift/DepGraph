import { useEffect, useState } from "react";
import {
	getPrivacy,
	type PrivacySettings,
	type PrivacyStatus,
	refreshOsv,
	savePrivacy,
} from "../../../privacy";
import styles from "./PrivacyView.module.css";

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
		(draft.osvLookupEnabled !== status.settings.osvLookupEnabled ||
			draft.osvDownloadEnabled !== status.settings.osvDownloadEnabled);

	return (
		<section className={styles.privacy} aria-labelledby="privacy-title">
			<h2 id="privacy-title">Privacy &amp; sources</h2>
			{!token ? (
				<p>
					Settings require the local dashboard service. Run{" "}
					<code>depgraph serve</code>.
				</p>
			) : (
				<>
					<p>
						These are user-controlled repository settings, not
						administrator-enforced policy.
					</p>
					<h3>OSV NuGet advisories</h3>
					<p>
						Lookups use a local dataset and do not send package names or
						versions to OSV. Downloads are disabled by default and occur only
						when requested. The download source can see your IP address and
						connection metadata.
					</p>
					<p>
						Source:{" "}
						<code>
							https://osv-vulnerabilities.storage.googleapis.com/NuGet/all.zip
						</code>
					</p>
					{draft && status && (
						<>
							<div className={styles.controls}>
								<label>
									<input
										type="checkbox"
										checked={draft.osvLookupEnabled}
										disabled={busy}
										onChange={(event) =>
											setDraft({
												...draft,
												osvLookupEnabled: event.target.checked,
											})
										}
									/>
									Enable local OSV advisory lookups
								</label>
								<label>
									<input
										type="checkbox"
										checked={draft.osvDownloadEnabled}
										disabled={busy}
										onChange={(event) =>
											setDraft({
												...draft,
												osvDownloadEnabled: event.target.checked,
											})
										}
									/>
									Allow manual downloads from OSV
								</label>
							</div>
							<p>
								{status.datasetAvailable
									? `Local dataset updated: ${status.datasetUpdatedAt ?? "unknown"}.`
									: "No local OSV dataset is available."}{" "}
								The local file time does not guarantee source freshness.
							</p>
							<div className={styles.actions}>
								<button
									type="button"
									disabled={busy || !dirty}
									onClick={() => void save()}
								>
									Save settings
								</button>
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
						</>
					)}
					{message && <p role="status">{message}</p>}
					{error && (
						<p role="alert" className={styles.error}>
							{error}
						</p>
					)}
					<h3>Dependency paths</h3>
					<p>
						<code>dotnet nuget why</code> can evaluate project code, access
						files, and contact configured NuGet sources. These settings do not
						restrict it; use only trusted repositories.
					</p>
				</>
			)}
		</section>
	);
}
