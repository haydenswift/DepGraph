import type { GraphEdge, GraphNode } from "./model";

export interface Point {
	x: number;
	y: number;
}

export interface GraphLayout {
	width: number;
	height: number;
	positions: Record<string, Point>;
}

export function layoutGraph(
	nodes: GraphNode[],
	edges: GraphEdge[],
): GraphLayout {
	const projects = nodes.filter((node) => node.type === "project");
	const packages = nodes.filter((node) => node.type === "package");
	const columns = Math.max(
		1,
		Math.min(8, Math.ceil(Math.sqrt(packages.length * 2.5))),
	);
	const rows = Math.ceil(packages.length / columns);
	const radius = Math.max(
		360,
		Math.hypot((columns * 200) / 2, (rows * 76) / 2) + 145,
		projects.length * 40,
	);
	const width = radius * 2 + 220;
	const height = radius * 2 + 140;
	const center = { x: width / 2, y: height / 2 };
	const positions: Record<string, Point> = {};

	projects.forEach((node, index) => {
		const angle = -Math.PI / 2 + (index * 2 * Math.PI) / projects.length;
		positions[node.id] = {
			x: center.x + Math.cos(angle) * radius,
			y: center.y + Math.sin(angle) * radius,
		};
	});

	const angles = new Map<string, number>();
	for (const node of packages) {
		const sources = edges
			.filter((edge) => edge.target === node.id)
			.map((edge) => positions[edge.source])
			.filter((point): point is Point => point !== undefined);
		angles.set(
			node.id,
			sources.length
				? Math.atan2(
						sources.reduce((sum, point) => sum + point.y - center.y, 0),
						sources.reduce((sum, point) => sum + point.x - center.x, 0),
					)
				: 0,
		);
	}
	packages.sort(
		(a, b) =>
			(angles.get(a.id) ?? 0) - (angles.get(b.id) ?? 0) ||
			a.label.localeCompare(b.label),
	);
	packages.forEach((node, index) => {
		const row = Math.floor(index / columns);
		const rowCount = Math.min(columns, packages.length - row * columns);
		positions[node.id] = {
			x: center.x + ((index % columns) - (rowCount - 1) / 2) * 200,
			y: center.y + (row - (rows - 1) / 2) * 76,
		};
	});
	return { width, height, positions };
}

function boundary(point: Point, toward: Point): Point {
	const dx = toward.x - point.x;
	const dy = toward.y - point.y;
	if (dx === 0 && dy === 0) return point;
	const scale = Math.min(
		dx === 0 ? Infinity : 75 / Math.abs(dx),
		dy === 0 ? Infinity : 22 / Math.abs(dy),
	);
	return { x: point.x + dx * scale, y: point.y + dy * scale };
}

export function edgePath(source: Point, target: Point, center: Point): string {
	const start = boundary(source, target);
	const end = boundary(target, source);
	const c1 = {
		x: start.x + (center.x - start.x) * 0.55,
		y: start.y + (center.y - start.y) * 0.55,
	};
	const c2 = {
		x: end.x + (center.x - end.x) * 0.55,
		y: end.y + (center.y - end.y) * 0.55,
	};
	return `M ${start.x} ${start.y} C ${c1.x} ${c1.y}, ${c2.x} ${c2.y}, ${end.x} ${end.y}`;
}
