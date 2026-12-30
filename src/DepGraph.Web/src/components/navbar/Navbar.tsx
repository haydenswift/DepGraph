import type { GraphView } from "../../model";
import styles from "./Navbar.module.css";

export type NavbarReport = "analyse" | "upgrade" | "integrations" | "privacy";

interface NavbarProps {
	activeView: GraphView;
	activeReport: NavbarReport | null;
	onGraphChange: (view: GraphView) => void;
	onReportChange: (report: NavbarReport) => void;
}

export default function Navbar({
	activeView,
	activeReport,
	onGraphChange,
	onReportChange,
}: NavbarProps) {
	return (
		<nav className={styles.navbar} aria-label="Dashboard navigation">
			<button
				type="button"
				className={activeReport === "analyse" ? styles.active : ""}
				aria-pressed={activeReport === "analyse"}
				onClick={() => onReportChange("analyse")}
			>
				Analyse
			</button>
			<button
				type="button"
				className={
					!activeReport && activeView === "architecture" ? styles.active : ""
				}
				aria-pressed={!activeReport && activeView === "architecture"}
				onClick={() => onGraphChange("architecture")}
			>
				Architecture
			</button>
			<button
				type="button"
				className={
					!activeReport && activeView === "dependency" ? styles.active : ""
				}
				aria-pressed={!activeReport && activeView === "dependency"}
				onClick={() => onGraphChange("dependency")}
			>
				Dependencies
			</button>
			<button
				type="button"
				className={activeReport === "upgrade" ? styles.active : ""}
				aria-pressed={activeReport === "upgrade"}
				onClick={() => onReportChange("upgrade")}
			>
				AI upgrade plan
			</button>
			<button
				type="button"
				className={activeReport === "integrations" ? styles.active : ""}
				aria-pressed={activeReport === "integrations"}
				onClick={() => onReportChange("integrations")}
			>
				Integrations
			</button>
			<button
				type="button"
				className={activeReport === "privacy" ? styles.active : ""}
				aria-pressed={activeReport === "privacy"}
				onClick={() => onReportChange("privacy")}
			>
				Privacy &amp; sources
			</button>
		</nav>
	);
}
