import { useMemo, useState } from "react";
import type { GraphReport } from "../../../model";
import { findPackagePaths } from "./paths";
import styles from "./WhyPackageView.module.css";

export function WhyPackageView({ report }: { report: GraphReport }) {
	const [query, setQuery] = useState("");
	const [selected, setSelected] = useState("");
	const packages = useMemo(
		() =>
			report.packages
				.filter((item) =>
					item.packageId.toLowerCase().includes(query.trim().toLowerCase()),
				)
				.sort((a, b) => a.packageId.localeCompare(b.packageId)),
		[report.packages, query],
	);
	const result = useMemo(
		() => findPackagePaths(report.dependencyGraphs ?? [], selected),
		[report.dependencyGraphs, selected],
	);
	const incomplete = report.dependencyGraphs?.filter(
		(graph) => graph.warnings.length > 0,
	);
	const skipped = report.analysisHealth?.projectOutcomes.filter(
		(project) => project.status === "skipped",
	);

	return (
		<section className={styles.report} aria-labelledby="why-package-title">
			<h2 id="why-package-title">Why is this package present?</h2>
			<p>
				Paths are reconstructed from restored project assets. They describe
				dependency relationships, not verified upgrade compatibility. Only
				analyzed projects are represented; see Analysis Health for limitations.
			</p>
			{report.dependencyGraphs === null ? (
				<p>Dependency paths were not recorded. Run analysis again.</p>
			) : (
				<>
					{(!!incomplete?.length || !!skipped?.length) && (
						<p className={styles.warning}>
							Some project dependency paths may be missing. See the collection
							warnings below and Analysis Health.
						</p>
					)}
					<div className={styles.controls}>
						<label htmlFor="why-search">Search packages</label>
						<input
							id="why-search"
							type="search"
							value={query}
							onChange={(event) => setQuery(event.target.value)}
						/>
						<label htmlFor="why-package">Package</label>
						<select
							id="why-package"
							value={selected}
							onChange={(event) => setSelected(event.target.value)}
						>
							<option value="">Select a package</option>
							{selected &&
								!packages.some((item) => item.packageId === selected) && (
									<option value={selected}>{selected}</option>
								)}
							{packages.map((item) => (
								<option key={item.packageId} value={item.packageId}>
									{item.packageId}
								</option>
							))}
						</select>
					</div>
					{packages.length === 0 && <p>No matching packages.</p>}
					{selected && result.groups.length === 0 && (
						<p>
							No path was recorded for {selected}. This does not prove that the
							package is absent.
						</p>
					)}
					{result.truncated && (
						<p className={styles.warning}>
							Results are limited to 100 paths, 40 dependency levels, or 50,000
							search steps.
						</p>
					)}
					{result.groups.map(({ graph, paths }) => (
						<div
							className={styles.group}
							key={`${graph.projectPath}:${graph.target}`}
						>
							<h3>{graph.project}</h3>
							<p>
								{graph.projectPath} · {graph.target}
							</p>
							<ul className={styles.paths}>
								{paths.map((path) => (
									<li key={JSON.stringify(path.map((node) => node.key))}>
										<span>{graph.project} (project)</span>
										{path.map((node) => (
											<span key={node.key}>
												{" → "}
												{node.name} {node.version} ({node.type})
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
		</section>
	);
}
