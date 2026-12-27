import { useState } from "react";
import { GraphExplorer } from "./components/graph/GraphExplorer";
import Header from "./components/header/Header";
import Navbar, { type NavbarReport } from "./components/navbar/Navbar";
import type { GraphNode, GraphReport, GraphView } from "./model";
import { AnalysisHealthView } from "./views/reports/AnalysisHealthView/AnalysisHealthView";
import { DependenciesReport } from "./views/reports/DependenciesReport/DependenciesReport";
import { ResolutionView } from "./views/reports/ResolutionView/ResolutionView";
import { UpgradePlanView } from "./views/reports/UpgradePlanView/UpgradePlanView";
import { IntegrationsView } from "./views/settings/IntegrationsView/IntegrationsView";

export function App({ report }: { report: GraphReport }) {
	const [activeView, setActiveView] = useState<GraphView>("architecture");
	const [activeReport, setActiveReport] = useState<NavbarReport | null>(
		"analyse",
	);
	const [initialPackageId, setInitialPackageId] = useState<string>();
	const [graphVersion, setGraphVersion] = useState(0);
	const [direct, setDirect] = useState(true);
	const [transitive, setTransitive] = useState(true);
	const [resolutionPackage, setResolutionPackage] = useState("");
	const [upgradeSelection, setUpgradeSelection] = useState({
		packageId: "",
		targetVersion: "",
	});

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

	function showResolution(packageId: string) {
		setResolutionPackage(packageId);
		setActiveReport("resolution");
	}

	function openUpgrade(packageId: string, targetVersion: string) {
		setUpgradeSelection({ packageId, targetVersion });
		setActiveReport("upgrade");
	}

	return (
		<>
			<Header report={report} />
			<Navbar
				activeView={activeView}
				activeReport={activeReport}
				onGraphChange={changeView}
				onReportChange={(next) => {
					if (next === "upgrade")
						setUpgradeSelection({ packageId: "", targetVersion: "" });
					setActiveReport(next);
				}}
			/>
			<div hidden={activeReport !== "analyse"}>
				<AnalysisHealthView report={report} />
			</div>
			{activeReport === "upgrade" && (
				<UpgradePlanView
					report={report}
					initialPackageId={upgradeSelection.packageId}
					initialTargetVersion={upgradeSelection.targetVersion}
				/>
			)}
			{activeReport === "resolution" && (
				<ResolutionView
					report={report}
					packageId={resolutionPackage}
					onBack={() => setActiveReport(null)}
					onOpenAi={openUpgrade}
				/>
			)}
			{activeReport === "integrations" && <IntegrationsView />}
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
					onPlanResolution={showResolution}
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
