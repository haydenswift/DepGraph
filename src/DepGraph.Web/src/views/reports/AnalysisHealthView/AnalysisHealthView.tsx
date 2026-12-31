import { useState } from "react";
import AnalysisControl from "../../../components/analysis/AnalysisControl";
import type { GraphReport } from "../../../model";
import styles from "./AnalysisHealthView.module.css";

export function AnalysisHealthView({ report }: { report: GraphReport }) {
	const [query, setQuery] = useState("");
	const health = report.analysisHealth;
	const projects = health?.projectOutcomes;
	const matching = projects?.filter((project) =>
		`${project.name} ${project.path ?? ""} ${project.status}`
			.toLowerCase()
			.includes(query.trim().toLowerCase()),
	);
	const occurrences = new Map<string, number>();
	const rows = matching?.map((project) => {
		const identity = JSON.stringify(project);
		const occurrence = occurrences.get(identity) ?? 0;
		occurrences.set(identity, occurrence + 1);
		return { project, key: `${identity}:${occurrence}` };
	});

	return (
		<>
			<section className={styles.health} aria-labelledby="health-title">
				<AnalysisControl>
					<h2 id="health-title">Health Check</h2>
				</AnalysisControl>
				<div className={styles.section}>
					<h3>Analysis summary</h3>
					<p>
						These are observed outcomes, not a coverage or correctness
						guarantee.
					</p>
					<dl className={styles.summary}>
						<div>
							<dt>Solution</dt>
							<dd>{report.solution || "Not recorded"}</dd>
						</div>
						<div>
							<dt>Analyzed at</dt>
							<dd>{report.analyzedAt || "Not recorded"}</dd>
						</div>
						<div>
							<dt>Projects loaded by MSBuild</dt>
							<dd>{projects?.length ?? "Not recorded"}</dd>
						</div>
						<div>
							<dt>Analyzed</dt>
							<dd>
								{projects?.filter((project) => project.status === "analyzed")
									.length ?? "Not recorded"}
							</dd>
						</div>
						<div>
							<dt>Skipped</dt>
							<dd>
								{projects?.filter((project) => project.status === "skipped")
									.length ?? "Not recorded"}
							</dd>
						</div>
					</dl>
					<p>
						Only projects loaded into the MSBuild workspace are counted.
						Projects that failed to load may be absent; check the workspace
						warnings below.
					</p>
				</div>

				<div className={styles.section}>
					<div className={styles.sectionHeading}>
						<div>
							<h3>Project outcomes</h3>
							<p>Review the projects loaded into the analysis workspace.</p>
						</div>
						{projects && (
							<span className={styles.count}>{projects.length} projects</span>
						)}
					</div>
					{projects ? (
						<div>
							<input
								className={styles.searchBar}
								aria-label="Search projects"
								placeholder="Search projects..."
								type="search"
								value={query}
								onChange={(event) => setQuery(event.target.value)}
							/>
							<div className={styles.table}>
								<table>
									<thead>
										<tr>
											<th>Project</th>
											<th>Path</th>
											<th>Outcome</th>
											<th>Package assets</th>
											<th>Reason</th>
										</tr>
									</thead>
									<tbody>
										{rows?.map(({ project, key }) => (
											<tr key={key}>
												<td>{project.name}</td>
												<td>{project.path ?? "Not available"}</td>
												<td>
													<span
														className={
															project.status === "analyzed"
																? styles.analyzed
																: styles.skipped
														}
													>
														{project.status}
													</span>
												</td>
												<td>
													{project.packageAssetsPresent === null
														? "Not checked"
														: project.packageAssetsPresent
															? "File found"
															: "File missing"}
												</td>
												<td>{project.reason ?? "—"}</td>
											</tr>
										))}
									</tbody>
								</table>
							</div>
							{matching?.length === 0 && <p>No matching project outcomes.</p>}
						</div>
					) : (
						<p>Project outcomes were not recorded. Run analysis again.</p>
					)}
				</div>

				<div className={styles.section}>
					<h3>Restore warnings</h3>
					<Warnings warnings={health?.restoreWarnings ?? null} />
				</div>
				<div className={styles.section}>
					<h3>Workspace warnings</h3>
					<Warnings
						warnings={
							report.workspaceWarningsAvailable
								? report.workspaceWarnings
								: null
						}
					/>
				</div>
				<div className={styles.section}>
					<h3>Available data and limitations</h3>
					<ul>
						<li>
							Package profiles and observed source usage are recorded for
							analyzed projects. Only the default obj/project.assets.json path
							is checked; a file being present does not prove its contents are
							complete.
						</li>
						<li>
							{report.architectureAvailable
								? "Project references were recorded."
								: "Project references were not recorded. Run analysis again."}
						</li>
						<li>
							Projects with duplicate names and framework-specific resolutions
							may be combined in the dependency graph and package summaries.
						</li>
						<li>
							Reflection, dynamic loading, configuration and runtime usage may
							not be detected. No warnings does not prove the analysis is
							complete.
						</li>
						<li>
							Failed analysis or restore does not update this report; its
							timestamp may represent an earlier successful run.
						</li>
					</ul>
				</div>
			</section>
		</>
	);
}

function Warnings({ warnings }: { warnings: string[] | null }) {
	if (warnings === null) return <p>Not recorded. Run analysis again.</p>;
	if (warnings.length === 0) return <p>None recorded.</p>;
	return <pre className={styles.warnings}>{warnings.join("\n\n")}</pre>;
}
