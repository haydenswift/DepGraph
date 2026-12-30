import { useMemo } from "react";
import type { GraphNode, GraphReport } from "../../../model";
import { CopilotHandoff } from "./CopilotHandoff";
import styles from "./DependenciesReport.module.css";
import { findPackagePaths } from "./paths";

export function DependencyDetails({
	node,
	report,
	expanded = false,
}: {
	node: GraphNode | undefined;
	report: GraphReport;
	expanded?: boolean;
}) {
	const evidence = useMemo(
		() =>
			node
				? report.evidence.filter((item) =>
						node.type === "project"
							? item.projectName === node.label
							: item.packageId.toLowerCase() === node.packageId?.toLowerCase(),
					)
				: [],
		[node, report.evidence],
	);
	const packageId = node?.type === "package" ? node.packageId : null;
	const audit = report.vulnerabilityAudit;
	const advisories = useMemo(
		() =>
			audit?.findings.filter(
				(finding) =>
					finding.packageId.toLowerCase() === packageId?.toLowerCase(),
			) ?? [],
		[audit, packageId],
	);
	const paths = useMemo(
		() => findPackagePaths(report.dependencyGraphs ?? [], packageId ?? ""),
		[report.dependencyGraphs, packageId],
	);
	const incomplete = useMemo(
		() => report.dependencyGraphs?.filter((graph) => graph.warnings.length > 0),
		[report.dependencyGraphs],
	);
	const skipped = report.analysisHealth?.projectOutcomes.some(
		(project) => project.status === "skipped",
	);
	
	// const [downloading, setDownloading] = useState(false);
	// const [downloadError, setDownloadError] = useState("");

	// async function downloadBundle() {
	// 	if (!packageId) return;
	// 	const token = document
	// 		.querySelector('meta[name="depgraph-token"]')
	// 		?.getAttribute("content");
	// 	if (!token) {
	// 		setDownloadError("Start `depgraph serve` to download package context.");
	// 		return;
	// 	}
	// 	setDownloading(true);
	// 	setDownloadError("");
	// 	try {
	// 		const response = await fetch("/api/upgrade-bundle", {
	// 			method: "POST",
	// 			headers: {
	// 				"Content-Type": "application/json",
	// 				"X-DepGraph-Token": token,
	// 			},
	// 			body: JSON.stringify({ packageId }),
	// 		});
	// 		if (!response.ok) {
	// 			const result: unknown = response.headers
	// 				.get("content-type")
	// 				?.includes("json")
	// 				? await response.json()
	// 				: null;
	// 			throw new Error(
	// 				typeof result === "object" &&
	// 					result !== null &&
	// 					"detail" in result &&
	// 					typeof result.detail === "string"
	// 					? result.detail
	// 					: `Could not download package context (HTTP ${response.status}).`,
	// 			);
	// 		}
	// 		const blob = await response.blob();
	// 		const url = URL.createObjectURL(blob);
	// 		const link = document.createElement("a");
	// 		link.href = url;
	// 		link.download = `${packageId}-ai-context.zip`;
	// 		document.body.append(link);
	// 		link.click();
	// 		link.remove();
	// 		window.setTimeout(() => URL.revokeObjectURL(url), 0);
	// 	} catch (cause) {
	// 		setDownloadError(
	// 			cause instanceof Error
	// 				? cause.message
	// 				: "Could not download package context.",
	// 		);
	// 	} finally {
	// 		setDownloading(false);
	// 	}
	// }

	return (
		<div className={styles.details}>
			<h2>{node?.label ?? "Graph summary"}</h2>
			<p>
				{node ? `${node.type} node` : "Select a node to inspect its evidence."}
			</p>
			<details className={styles.section} open={expanded || undefined}>
				<summary>
					Vulnerabilities
					{advisories.length > 0 ? ` (${advisories.length})` : ""}
				</summary>
				{!packageId ? (
					<p>Select a package node to see its vulnerability information.</p>
				) : !audit ? (
					<p>Vulnerability information was not recorded. Run analysis again.</p>
				) : (
					<>
						<p>Checked: {audit.checkedAt}</p>
						{audit.source && <p>Source: {audit.source}</p>}
						{audit.datasetUpdatedAt && (
							<p>Local dataset file updated: {audit.datasetUpdatedAt}</p>
						)}
						{audit.error && (
							<p className={styles.warning}>Check incomplete: {audit.error}</p>
						)}
						{advisories.length === 0 ? (
							<p>
								{audit.error
									? "Unknown: the vulnerability check did not complete reliably."
									: "Unknown: no advisories were reported for this package. This does not mean it is safe."}
							</p>
						) : (
							<>
								<p>
									A red node means at least one resolved version is affected,
									not necessarily every version.
								</p>
								<ul>
									{advisories.map((finding) => (
										<li
											key={JSON.stringify([
												finding.projectPath,
												finding.framework,
												finding.version,
												finding.advisory,
											])}
										>
											<strong>{finding.severity}</strong> · {finding.version}
											<br />
											{finding.projectPath} · {finding.framework}
											<br />
											<a
												href={finding.advisory}
												target="_blank"
												rel="noopener noreferrer"
											>
												View advisory
											</a>
										</li>
									))}
								</ul>
							</>
						)}
						<p>Source coverage and data freshness are not verified.</p>
						{packageId && (
							<section aria-label="AI handoff">
								{advisories.length > 0 && (
									<CopilotHandoff
										key={packageId}
										packageId={packageId}
										findings={advisories}
									/>
								)}
								{/* <button type="button" disabled={downloading} onClick={downloadBundle}>
									{downloading ? "Preparing bundle…" : "Download AI context bundle"}
								</button>
								<p>
									Includes this package’s generated skill and Markdown references, not
									source files. Paths, symbols, and warnings may be sensitive; review
									before sharing.
								</p>
								{downloadError && (
									<p className={styles.warning} role="alert">
										{downloadError}
									</p>
								)} */}
							</section>
						)}
					</>
				)}
			</details>
			<details className={styles.section} open={expanded || undefined}>
				<summary>Usage evidence</summary>
				{!node ? (
					<p>Select a project or package node.</p>
				) : evidence.length === 0 ? (
					<p>No source evidence is available.</p>
				) : (
					<ul>
						{evidence.map((item) => (
							<li
								key={`${item.packageId}:${item.projectName}:${item.file}:${item.line}:${item.symbol}`}
							>
								<code>
									{item.projectName} / {item.file}:{item.line}
								</code>
								<br />
								{item.symbol}
								<br />
								<small>
									{item.confidence}
									{item.isDirect ? ", direct" : ", transitive or indirect"}
								</small>
							</li>
						))}
					</ul>
				)}
			</details>
			<details className={styles.section} open={expanded || undefined}>
				<summary>Why this package?</summary>
				{!packageId ? (
					<p>Select a package node to see its dependency paths.</p>
				) : report.dependencyGraphs === null ? (
					<p>Dependency paths were not recorded. Run analysis again.</p>
				) : (
					<>
						<p>
							Paths come from restored project assets. They describe dependency
							relationships, not verified compatibility. Only analyzed projects
							are represented; see Analysis Health for limitations.
						</p>
						{(!!incomplete?.length || skipped) && (
							<p className={styles.warning}>
								Some project dependency paths may be missing. See the collection
								warnings below and Analysis Health.
							</p>
						)}
						{paths.groups.length === 0 && (
							<p>
								No path was recorded for {packageId}. This does not prove that
								the package is absent.
							</p>
						)}
						{paths.truncated && (
							<p className={styles.warning}>
								Results are limited to 100 paths, 40 dependency levels, or
								50,000 search steps.
							</p>
						)}
						{paths.groups.map(({ graph, paths: groupPaths }) => (
							<div
								className={styles.group}
								key={`${graph.projectPath}:${graph.target}`}
							>
								<h3>{graph.project}</h3>
								<p>
									{graph.projectPath} · {graph.target}
								</p>
								<ul>
									{groupPaths.map((path) => (
										<li key={JSON.stringify(path.map((item) => item.key))}>
											<span>{graph.project} (project)</span>
											{path.map((item) => (
												<span key={item.key}>
													{" → "}
													{item.name} {item.version} ({item.type})
												</span>
											))}
										</li>
									))}
								</ul>
							</div>
						))}
						{!!incomplete?.length && (
							<details className={styles.warnings}>
								<summary>Dependency collection warnings</summary>
								{incomplete.map((graph) => (
									<div key={`${graph.projectPath}:${graph.target}`}>
										<h3>
											{graph.projectPath} · {graph.target}
										</h3>
										<ul>
											{graph.warnings.map((warning) => (
												<li key={warning}>{warning}</li>
											))}
										</ul>
									</div>
								))}
							</details>
						)}
					</>
				)}
			</details>
		</div>
	);
}
