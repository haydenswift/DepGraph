import { useState } from "react";
import { GraphExplorer } from "./components/graph/GraphExplorer";
import Header from "./components/header/Header";
import Navbar, { type NavbarReport } from "./components/navbar/Navbar";
import type { GraphNode, GraphReport, GraphView } from "./model";
import { AnalysisHealthView } from "./views/reports/AnalysisHealthView/AnalysisHealthView";
import { DependenciesReport } from "./views/reports/DependenciesReport/DependenciesReport";
import { UpgradePlanView } from "./views/reports/UpgradePlanView/UpgradePlanView";
import { IntegrationsView } from "./views/settings/IntegrationsView/IntegrationsView";
import { PrivacyView } from "./views/settings/PrivacyView/PrivacyView";

export function App({ report }: { report: GraphReport }) {
	const [activeView, setActiveView] = useState<GraphView>("architecture");
	const [activeReport, setActiveReport] = useState<NavbarReport | null>(
		"analyse",
	);
	const [initialPackageId, setInitialPackageId] = useState<string>();
	const [graphVersion, setGraphVersion] = useState(0);
	const [direct, setDirect] = useState(true);
	const [transitive, setTransitive] = useState(true);

	function changeView(next: GraphView) {
		setActiveReport(null);
		setActiveView(next);
		setInitialPackageId(undefined);
		setGraphVersion((previous) => previous + 1);
	}

	function drillDown(packageId: string) {
		setActiveReport(null);
		setActiveView("dependency");
		setInitialPackageId(packageId);
		setDirect(true);
		setTransitive(true);
		setGraphVersion((previous) => previous + 1);
	}

	return (
		<>
			<Header report={report} />
			<Navbar
				activeView={activeView}
				activeReport={activeReport}
				onGraphChange={changeView}
				onReportChange={setActiveReport}
			/>
			<div hidden={activeReport !== "analyse"}>
				<AnalysisHealthView report={report} />
			</div>
			{activeReport === "upgrade" && <UpgradePlanView report={report} />}
			{activeReport === "integrations" && <IntegrationsView />}
			{activeReport === "privacy" && <PrivacyView />}
			{activeView === "dependency" ? (
				<DependenciesReport
					key={graphVersion}
					report={report}
					hidden={activeReport !== null}
					initialPackageId={initialPackageId}
					direct={direct}
					transitive={transitive}
					onDirectChange={setDirect}
					onTransitiveChange={setTransitive}
				/>
			) : (
				<GraphExplorer
					key={graphVersion}
					report={report}
					view="architecture"
					hidden={activeReport !== null}
					direct={direct}
					transitive={transitive}
					onDirectChange={setDirect}
					onTransitiveChange={setTransitive}
					renderDetails={(node) => (
						<ArchitectureDetails
							node={node}
							report={report}
							drillDown={drillDown}
						/>
					)}
				/>
			)}
		</>
	);
}

function ArchitectureDetails({
	node,
	report,
	drillDown,
}: {
	node: GraphNode | undefined;
	report: GraphReport;
	drillDown: (id: string) => void;
}) {
	if (!node)
		return (
			<div>
				<h2>Graph summary</h2>
				<p>Select a node to inspect its evidence.</p>
			</div>
		);
	const packages = report.packages.filter(
		(item) =>
			item.directProjects.includes(node.label) ||
			item.transitiveProjects.includes(node.label),
	);
	return (
		<div>
			<h2>{node.label}</h2>
			<p>Project node</p>
			<h3>Packages used by this project</h3>
			{packages.length === 0 ? (
				<p>No NuGet package dependencies are recorded for this project.</p>
			) : (
				<ul>
					{packages.map((item) => (
						<li key={item.packageId}>
							<button
								type="button"
								className="package-link"
								onClick={() => drillDown(item.packageId)}
							>
								{item.packageId} {item.version}
							</button>
							<br />
							<small>
								{item.directProjects.includes(node.label)
									? "direct"
									: "transitive"}
							</small>
						</li>
					))}
				</ul>
			)}
		</div>
	);
}
