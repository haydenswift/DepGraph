import { useState } from "react";
import type { GraphReport } from "../../../model";
import { DependencyDetails } from "../DependenciesReport/DependencyDetails";
import styles from "./ResolutionView.module.css";

export function ResolutionView({
	report,
	packageId,
	onBack,
	onOpenAi,
}: {
	report: GraphReport;
	packageId: string;
	onBack: () => void;
	onOpenAi: (packageId: string, targetVersion: string) => void;
}) {
	const [targetVersion, setTargetVersion] = useState("");
	const node = report.nodes.find(
		(item) =>
			item.type === "package" &&
			item.packageId?.toLowerCase() === packageId.toLowerCase(),
	);

	return (
		<section className={styles.workspace} aria-labelledby="resolution-title">
			<button type="button" onClick={onBack}>
				← Back to dependencies
			</button>
			<header className={styles.header}>
				<h2 id="resolution-title">Plan resolution: {packageId}</h2>
				<p>
					Review the recorded evidence and choose an approach. This workspace is
					read-only: it does not change files, fetch advisory details, or run
					restore, build or tests.
				</p>
			</header>
			{!node ? (
				<p role="alert">This package is not present in the current report.</p>
			) : (
				<div className={styles.columns}>
					<div className={styles.card}>
						<h3>Recorded evidence</h3>
						<DependencyDetails node={node} report={report} expanded />
					</div>
					<div>
						<section className={styles.card}>
							<h3>Suggested investigation</h3>
							<ol>
								<li>
									Review each advisory and affected project and framework. Check
									the linked source for applicable fixed versions; fixed
									versions are not recorded by this analysis.
								</li>
								<li>
									Inspect the dependency paths. For a direct reference, locate
									the controlling project or central package version. For a
									transitive dependency, consider updating the direct parent and
									verify the resulting path.
								</li>
								<li>
									After reviewing and making an appropriate change separately,
									run restore, build and relevant tests, then reanalyse. An
									advisory no longer being reported does not prove safety.
								</li>
							</ol>
							<p className={styles.notice}>
								No target version, compatibility, exploitability or fix has been
								verified. Advisory coverage and freshness are unknown.
							</p>
						</section>
						<section className={styles.card}>
							<h3>Optional AI review</h3>
							<p>
								Enter a proposed version if you have one. The AI plan is
								unverified; you will review the exact request and explicitly
								approve it before anything is sent to the configured model.
							</p>
							<label htmlFor="resolution-target">
								Proposed target version (optional)
							</label>
							<input
								id="resolution-target"
								value={targetVersion}
								maxLength={100}
								onChange={(event) => setTargetVersion(event.target.value)}
								placeholder="e.g. 2.0.0"
							/>
							<button
								type="button"
								onClick={() => onOpenAi(packageId, targetVersion.trim())}
							>
								Open AI upgrade plan
							</button>
						</section>
					</div>
				</div>
			)}
		</section>
	);
}
