import type { GraphReport } from "../../model";
import styles from "./Header.module.css";

export default function Header({ report }: { report: GraphReport }) {
	return (
		<header className={styles.header}>
			<div className={styles.brand}>
				<svg className={styles.mark} viewBox="0 0 32 32" aria-hidden="true">
					<path d="M8 8h7l9 8-9 8H8l9-8z" />
					<circle cx="8" cy="8" r="3" />
					<circle cx="8" cy="24" r="3" />
					<circle cx="24" cy="16" r="3" />
				</svg>
				<h1>
					DepGraph <span>Dashboard</span>
				</h1>
			</div>
			<div className={styles.meta}>
				<div className={styles.solution}>
					{report.solution || "No solution recorded"}
				</div>
				<div>
					{report.analyzedAt
						? `Analyzed ${report.analyzedAt}`
						: "Analysis date not recorded"}
				</div>
			</div>
		</header>
	);
}
