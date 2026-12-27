import type { CSSProperties } from "react";
import { useEffect, useRef, useState } from "react";

const minimumSidebarWidth = 240;
const minimumContentWidth = 280;
const dividerWidth = 4;

export function useResizableSidebar({
	enabled,
	initialWidth,
	label,
	controls,
}: {
	enabled: boolean;
	initialWidth: number;
	label: string;
	controls: string;
}) {
	const [sidebarWidth, setSidebarWidth] = useState(initialWidth);
	const [containerWidth, setContainerWidth] = useState(0);
	const containerRef = useRef<HTMLElement>(null);
	const drag = useRef<{
		pointerId: number;
		startX: number;
		width: number;
	} | null>(null);
	const maximumWidth = containerWidth
		? Math.max(
				minimumSidebarWidth,
				containerWidth - minimumContentWidth - dividerWidth,
			)
		: initialWidth;
	const width = Math.min(sidebarWidth, maximumWidth);
	const style: CSSProperties & { "--sidebar-width": string } = {
		"--sidebar-width": `${width}px`,
	};

	useEffect(() => {
		const element = containerRef.current;
		if (!element || !enabled) return;
		const observer = new ResizeObserver(([entry]) => {
			if (entry) setContainerWidth(entry.contentRect.width);
		});
		observer.observe(element);
		return () => {
			observer.disconnect();
			drag.current = null;
		};
	}, [enabled]);

	function resize(next: number) {
		setSidebarWidth(
			Math.max(minimumSidebarWidth, Math.min(maximumWidth, next)),
		);
	}

	const divider = enabled && (
		<hr
			className="sidebar-resizer"
			tabIndex={0}
			aria-label={label}
			aria-orientation="vertical"
			aria-controls={controls}
			aria-valuemin={minimumSidebarWidth}
			aria-valuemax={maximumWidth}
			aria-valuenow={width}
			aria-valuetext={`${width} pixels`}
			onPointerDown={(event) => {
				if (event.button !== 0) return;
				drag.current = {
					pointerId: event.pointerId,
					startX: event.clientX,
					width,
				};
				event.currentTarget.setPointerCapture(event.pointerId);
			}}
			onPointerMove={(event) => {
				if (drag.current?.pointerId !== event.pointerId) return;
				resize(drag.current.width + drag.current.startX - event.clientX);
			}}
			onPointerUp={(event) => {
				if (drag.current?.pointerId === event.pointerId) drag.current = null;
			}}
			onPointerCancel={(event) => {
				if (drag.current?.pointerId === event.pointerId) drag.current = null;
			}}
			onLostPointerCapture={(event) => {
				if (drag.current?.pointerId === event.pointerId) drag.current = null;
			}}
			onKeyDown={(event) => {
				const next =
					event.key === "ArrowLeft"
						? width + 20
						: event.key === "ArrowRight"
							? width - 20
							: event.key === "Home"
								? maximumWidth
								: event.key === "End"
									? minimumSidebarWidth
									: null;
				if (next === null) return;
				event.preventDefault();
				resize(next);
			}}
		/>
	);

	return { containerRef, style, divider };
}
