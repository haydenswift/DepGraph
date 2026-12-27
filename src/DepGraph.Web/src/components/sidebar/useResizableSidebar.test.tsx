import { renderToStaticMarkup } from "react-dom/server";
import { expect, it } from "vitest";
import { useResizableSidebar } from "./useResizableSidebar";

function Example({ enabled }: { enabled: boolean }) {
	const sidebar = useResizableSidebar({
		enabled,
		initialWidth: 390,
		label: "Resize connection settings",
		controls: "connection-settings",
	});
	return (
		<section ref={sidebar.containerRef} style={sidebar.style}>
			{sidebar.divider}
			<aside id="connection-settings" />
		</section>
	);
}

it("renders an accessible divider only when the sidebar is enabled", () => {
	const open = renderToStaticMarkup(<Example enabled />);
	expect(open).toContain('aria-label="Resize connection settings"');
	expect(open).toContain('aria-controls="connection-settings"');
	expect(open).toContain('aria-valuenow="390"');
	expect(renderToStaticMarkup(<Example enabled={false} />)).not.toContain(
		"<hr",
	);
});
