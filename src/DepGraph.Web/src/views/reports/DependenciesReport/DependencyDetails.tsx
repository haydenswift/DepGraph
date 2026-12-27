import { useMemo } from "react";
import type { GraphNode, GraphReport } from "../../../model";
import styles from "./DependenciesReport.module.css";
import { findPackagePaths } from "./paths";

export function DependencyDetails({
	node,
	report,
}: {
	node: GraphNode | undefined;
	report: GraphReport;
}) {
	const evidence = useMemo(
		() =>
			node
				? report.evidence.filter((item) =>
						node.type === "project"
							? item.projectName === node.label
							: item.packageId === node.packageId,
					)
				: [],
		[node, report.evidence],
	);
	const packageId = node?.type === "package" ? node.packageId : null;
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

	return (
		<div className={styles.details}>
			<h2>{node?.label ?? "Graph summary"}</h2>
			<p>
				{node ? `${node.type} node` : "Select a node to inspect its evidence."}
			</p>
			<details className={styles.section}>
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
			<details className={styles.section}>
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
