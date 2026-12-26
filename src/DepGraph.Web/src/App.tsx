import type { PointerEvent as ReactPointerEvent } from "react";
import { useEffect, useMemo, useRef, useState } from "react";
import { AnalysisHealthView } from "./views/reports/AnalysisHealthView/AnalysisHealthView";
import { UpgradePlanView } from "./views/reports/UpgradePlanView/UpgradePlanView";
import { WhyPackageView } from "./views/reports/WhyPackageView/WhyPackageView";
import type { Point } from "./layout";
import { edgePath, layoutGraph } from "./layout";
import type { GraphNode, GraphReport, GraphView } from "./model";
import { filterGraph } from "./model";
import Header from "./components/header/Header";
import Summary from "./components/summary/Summary";

interface ViewBox {
	x: number;
	y: number;
	width: number;
	height: number;
}
interface Drag {
	id: string | null;
	start: Point;
	initial: Point;
	matrix: DOMMatrix;
	moved: boolean;
}

export function App({ report }: { report: GraphReport }) {
	const [activeView, setActiveView] = useState<GraphView>("architecture");
	const [activeReport, setActiveReport] = useState<
		"health" | "why" | "upgrade" | null
	>(null);
	const [query, setQuery] = useState("");
	const [direct, setDirect] = useState(true);
	const [transitive, setTransitive] = useState(true);
	const [selected, setSelected] = useState<string | null>(null);
	const [positions, setPositions] = useState<Record<string, Point>>({});
	const [viewBox, setViewBox] = useState<ViewBox | null>(null);
	const svg = useRef<SVGSVGElement>(null);
	const drag = useRef<Drag | null>(null);
	const visible = useMemo(
		() => filterGraph(report, activeView, query, direct, transitive),
		[report, activeView, query, direct, transitive],
	);
	const layout = useMemo(
		() => layoutGraph(visible.nodes, visible.edges),
		[visible],
	);
	const box = viewBox ?? {
		x: 0,
		y: 0,
		width: layout.width,
		height: layout.height,
	};
	const location = (id: string) => positions[id] ?? layout.positions[id];
	const selectedNode = visible.nodes.find((node) => node.id === selected);
	const warnings = [
		...(report.analysisHealth?.restoreWarnings ?? []),
		...report.workspaceWarnings,
	];

	function reset() {
		setSelected(null);
		setPositions({});
		setViewBox(null);
	}

	function changeView(next: GraphView) {
		setActiveReport(null);
		setActiveView(next);
		setQuery("");
		reset();
	}

	function graphPoint(
		clientX: number,
		clientY: number,
		inverse?: DOMMatrix,
	): Point | null {
		const element = svg.current;
		const matrix = inverse ?? element?.getScreenCTM()?.inverse();
		if (!element || !matrix) return null;
		const point = element.createSVGPoint();
		point.x = clientX;
		point.y = clientY;
		const transformed = point.matrixTransform(matrix);
		return { x: transformed.x, y: transformed.y };
	}

	function startDrag(event: ReactPointerEvent<SVGElement>, node?: GraphNode) {
		if (event.button !== 0) return;
		const matrix = svg.current?.getScreenCTM()?.inverse();
		if (!matrix) return;
		const point = graphPoint(event.clientX, event.clientY, matrix);
		const initial = node ? location(node.id) : { x: box.x, y: box.y };
		if (!point || !initial) return;
		svg.current?.setPointerCapture(event.pointerId);
		drag.current = {
			id: node?.id ?? null,
			start: point,
			initial,
			matrix,
			moved: false,
		};
	}

	function moveDrag(event: ReactPointerEvent<SVGSVGElement>) {
		const current = drag.current;
		if (!current) return;
		const point = graphPoint(event.clientX, event.clientY, current.matrix);
		if (!point) return;
		const dx = point.x - current.start.x;
		const dy = point.y - current.start.y;
		if (Math.hypot(dx, dy) > 3) current.moved = true;
		if (current.id) {
			const id = current.id;
			setPositions((previous) => ({
				...previous,
				[id]: { x: current.initial.x + dx, y: current.initial.y + dy },
			}));
		} else {
			setViewBox((previous) => ({
				...(previous ?? box),
				x: current.initial.x - dx,
				y: current.initial.y - dy,
			}));
		}
	}

	function endDrag(event: ReactPointerEvent<SVGSVGElement>) {
		const current = drag.current;
		if (current?.id && !current.moved) setSelected(current.id);
		drag.current = null;
		if (event.currentTarget.hasPointerCapture(event.pointerId))
			event.currentTarget.releasePointerCapture(event.pointerId);
	}

	function zoom(factor: number) {
		const width = box.width * factor;
		const height = box.height * factor;
		setViewBox({
			x: box.x + (box.width - width) / 2,
			y: box.y + (box.height - height) / 2,
			width,
			height,
		});
	}

	useEffect(() => {
		const element = svg.current;
		if (!element) return;
		function wheel(event: WheelEvent) {
			event.preventDefault();
			const factor = event.deltaY > 0 ? 1.1 : 0.9;
			const width = box.width * factor;
			const height = box.height * factor;
			setViewBox({
				x: box.x + (box.width - width) / 2,
				y: box.y + (box.height - height) / 2,
				width,
				height,
			});
		}
		element.addEventListener("wheel", wheel, { passive: false });
		return () => element.removeEventListener("wheel", wheel);
	}, [box.x, box.y, box.width, box.height]);

	function drillDown(packageId: string) {
		setActiveView("dependency");
		setQuery(packageId);
		setDirect(true);
		setTransitive(true);
		reset();
	}

	return (
		<>
			<Header report={report} />
			{warnings.length > 0 && (
				<Summary warnings={warnings} />
			)}
			<div className="toolbar">
				<div className="tabs">
					<button
						type="button"
						className={
							!activeReport && activeView === "architecture" ? "active" : ""
						}
						onClick={() => changeView("architecture")}
					>
						Architecture
					</button>
					<button
						type="button"
						className={
							!activeReport && activeView === "dependency" ? "active" : ""
						}
						onClick={() => changeView("dependency")}
					>
						Dependencies
					</button>
					<button
						type="button"
						className={activeReport === "health" ? "active" : ""}
						onClick={() => setActiveReport("health")}
					>
						Health Check
					</button>
					<button
						type="button"
						className={activeReport === "why" ? "active" : ""}
						onClick={() => setActiveReport("why")}
					>
						Why this package?
					</button>
					<button
						type="button"
						className={activeReport === "upgrade" ? "active" : ""}
						onClick={() => setActiveReport("upgrade")}
					>
						AI upgrade plan
					</button>
				</div>
				{!activeReport && (
					<>
						<input
							type="search"
							aria-label="Search graph"
							placeholder="Search projects or packages..."
							value={query}
							onChange={(event) => {
								setQuery(event.target.value);
								reset();
							}}
						/>
						<label>
							<input
								type="checkbox"
								checked={direct}
								onChange={(event) => {
									setDirect(event.target.checked);
									reset();
								}}
							/>{" "}
							Direct
						</label>
						<label>
							<input
								type="checkbox"
								checked={transitive}
								onChange={(event) => {
									setTransitive(event.target.checked);
									reset();
								}}
							/>{" "}
							Transitive
						</label>
						<button
							type="button"
							aria-label="Zoom out"
							onClick={() => zoom(1.25)}
						>
							−
						</button>
						<button
							type="button"
							aria-label="Zoom in"
							onClick={() => zoom(0.8)}
						>
							+
						</button>
						<button type="button" onClick={() => setViewBox(null)}>
							Fit
						</button>
						<span className="stats">
							{visible.nodes.length} nodes · {visible.edges.length} edges
						</span>
					</>
				)}
			</div>
			{activeReport === "health" && <AnalysisHealthView report={report} />}
			{activeReport === "why" && <WhyPackageView report={report} />}
			{activeReport === "upgrade" && <UpgradePlanView report={report} />}
			{!activeReport &&
				activeView === "architecture" &&
				!report.architectureAvailable && (
					<div className="notice">
						Project references are unavailable in this report. Run depgraph
						analyze again.
					</div>
				)}
			<main hidden={activeReport !== null}>
				<section className="graph" aria-label="Dependency graph">
					<svg
						ref={svg}
						role="img"
						aria-label="Project and package dependency graph"
						viewBox={`${box.x} ${box.y} ${box.width} ${box.height}`}
						onPointerDown={(event) => startDrag(event)}
						onPointerMove={moveDrag}
						onPointerUp={endDrag}
						onPointerCancel={() => {
							drag.current = null;
						}}
					>
						<defs>
							<marker
								id="arrow"
								viewBox="0 0 10 10"
								refX="9"
								refY="5"
								markerWidth="7"
								markerHeight="7"
								orient="auto-start-reverse"
							>
								<path d="M 0 0 L 10 5 L 0 10 z" fill="#9ca3af" />
							</marker>
						</defs>
						{visible.edges.map((edge) => {
							const source = location(edge.source);
							const target = location(edge.target);
							if (!source || !target) return null;
							return (
								<path
									key={`${edge.source}|${edge.target}|${edge.kind}`}
									className={`edge ${edge.kind}`}
									d={edgePath(source, target, {
										x: layout.width / 2,
										y: layout.height / 2,
									})}
								/>
							);
						})}
						{visible.nodes.map((node) => {
							const position = location(node.id);
							if (!position) return null;
							return (
								// biome-ignore lint/a11y/useSemanticElements: SVG nodes cannot be HTML buttons.
								<g
									key={node.id}
									className={`node ${node.type}${selected === node.id ? " selected" : ""}`}
									role="button"
									tabIndex={0}
									aria-label={node.label}
									transform={`translate(${position.x - 75},${position.y - 22})`}
									onPointerDown={(event) => {
										event.stopPropagation();
										startDrag(event, node);
									}}
									onKeyDown={(event) => {
										if (event.key === "Enter" || event.key === " ") {
											event.preventDefault();
											setSelected(node.id);
										}
									}}
								>
									<rect width="150" height="44" />
									<text x="75" y="18" textAnchor="middle">
										{node.label.length > 24
											? `${node.label.slice(0, 21)}...`
											: node.label}
									</text>
									<text x="75" y="34" textAnchor="middle" className="subtitle">
										{node.type}
									</text>
								</g>
							);
						})}
					</svg>
				</section>
				<aside>
					<div className="legend">
						<span>🔵 Project</span>
						<span>🟣 Package</span>
						<span>🟢 Direct</span>
						<span>🟡 Transitive</span>
					</div>
					<Details
						node={selectedNode}
						view={activeView}
						report={report}
						drillDown={drillDown}
					/>
				</aside>
			</main>
		</>
	);
}

function Details({
	node,
	view,
	report,
	drillDown,
}: {
	node: GraphNode | undefined;
	view: GraphView;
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
	if (view === "architecture") {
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
	const evidence = report.evidence.filter((item) =>
		node.type === "project"
			? item.projectName === node.label
			: item.packageId === node.packageId,
	);
	return (
		<div>
			<h2>{node.label}</h2>
			<p>{node.type} node</p>
			<h3>Usage evidence</h3>
			{evidence.length === 0 ? (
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
		</div>
	);
}
