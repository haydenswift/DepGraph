import type { ReactNode, PointerEvent as ReactPointerEvent } from "react";
import { useEffect, useMemo, useRef, useState } from "react";
import type { Point } from "../../layout";
import { edgePath, layoutGraph } from "../../layout";
import type { GraphNode, GraphReport, GraphView } from "../../model";
import { filterGraph } from "../../model";
import { useResizableSidebar } from "../sidebar/useResizableSidebar";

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

interface GraphExplorerProps {
	report: GraphReport;
	view: GraphView;
	hidden: boolean;
	initialPackageId?: string;
	direct: boolean;
	transitive: boolean;
	onDirectChange: (value: boolean) => void;
	onTransitiveChange: (value: boolean) => void;
	renderDetails: (node: GraphNode | undefined) => ReactNode;
}

export function GraphExplorer({
	report,
	view,
	hidden,
	initialPackageId,
	direct,
	transitive,
	onDirectChange,
	onTransitiveChange,
	renderDetails,
}: GraphExplorerProps) {
	const [query, setQuery] = useState(initialPackageId ?? "");
	const [selected, setSelected] = useState<string | null>(
		() =>
			report.nodes.find(
				(node) =>
					node.type === "package" &&
					initialPackageId !== undefined &&
					node.packageId?.toLowerCase() === initialPackageId.toLowerCase(),
			)?.id ?? null,
	);
	const [positions, setPositions] = useState<Record<string, Point>>({});
	const [viewBox, setViewBox] = useState<ViewBox | null>(null);
	const svg = useRef<SVGSVGElement>(null);
	const drag = useRef<Drag | null>(null);
	const sidebar = useResizableSidebar({
		enabled: view === "dependency",
		initialWidth: 340,
		label: "Resize dependency details",
		controls: "dependency-details",
	});
	const visible = useMemo(
		() => filterGraph(report, view, query, direct, transitive),
		[report, view, query, direct, transitive],
	);
	const vulnerablePackages = useMemo(
		() =>
			new Set(
				report.vulnerabilityAudit?.findings.map((finding) =>
					finding.packageId.toLowerCase(),
				) ?? [],
			),
		[report.vulnerabilityAudit],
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
	function reset() {
		setSelected(null);
		setPositions({});
		setViewBox(null);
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

	return (
		<>
			{!hidden && (
				<div className="toolbar">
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
								onDirectChange(event.target.checked);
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
								onTransitiveChange(event.target.checked);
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
					<button type="button" aria-label="Zoom in" onClick={() => zoom(0.8)}>
						+
					</button>
					<button type="button" onClick={() => setViewBox(null)}>
						Fit
					</button>
					<span className="stats">
						{visible.nodes.length} nodes · {visible.edges.length} edges
					</span>
				</div>
			)}
			{!hidden && view === "architecture" && !report.architectureAvailable && (
				<div className="notice">
					Project references are unavailable in this report. Run analysis again.
				</div>
			)}
			{!hidden && view === "dependency" && !report.vulnerabilityAudit && (
				<div className="notice">
					Vulnerability information was not recorded. Run analysis again.
				</div>
			)}
			{!hidden && view === "dependency" && report.vulnerabilityAudit?.error && (
				<div className="notice">
					Vulnerability check incomplete: {report.vulnerabilityAudit.error}
				</div>
			)}
			<main
				ref={sidebar.containerRef}
				hidden={hidden}
				className={view === "dependency" ? "resizable-graph" : undefined}
				style={view === "dependency" ? sidebar.style : undefined}
			>
				<section className="graph" aria-label="Dependency graph">
					<div className="legend">
						<span className="legend-project">Project</span>
						<span className="legend-package">Package</span>
						{view === "dependency" && (
							<span className="legend-vulnerable">Vulnerable package</span>
						)}
						{view === "dependency" && (
							<span>Other packages: status unknown</span>
						)}
						<span className="legend-direct">Direct</span>
						<span className="legend-transitive">Transitive</span>
					</div>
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
							const vulnerable =
								node.type === "package" &&
								node.packageId !== null &&
								vulnerablePackages.has(node.packageId.toLowerCase());
							return (
								// biome-ignore lint/a11y/useSemanticElements: SVG nodes cannot be HTML buttons.
								<g
									key={node.id}
									className={`node ${node.type}${vulnerable ? " vulnerable" : ""}${selected === node.id ? " selected" : ""}`}
									role="button"
									tabIndex={0}
									aria-label={
										vulnerable
											? `${node.label}, known vulnerability reported`
											: node.label
									}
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
									<foreignObject width="150" height="44">
										<div className="node-content">
											<span className="node-label">
												{node.label.length > 24
													? `${node.label.slice(0, 21)}...`
													: node.label}
											</span>
											<span className="subtitle">
												{vulnerable ? "vulnerable package" : node.type}
											</span>
										</div>
									</foreignObject>
								</g>
							);
						})}
					</svg>
				</section>
				{sidebar.divider}
				<aside id={view === "dependency" ? "dependency-details" : undefined}>
					{renderDetails(selectedNode)}
				</aside>
			</main>
		</>
	);
}
