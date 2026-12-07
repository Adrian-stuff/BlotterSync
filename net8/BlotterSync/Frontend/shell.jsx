import React, { useEffect, useState } from "react";
import { Icon } from "./icons";
import { SyncLabel } from "./workspace-views";

// [icon, nav label, page heading, page description]
export const deskPages = {
  overview: ["grid", "Overview", "Incident overview", "What needs your attention today, with the latest records at your desk."],
  incidents: ["folder", "Incident register", "Incident register", "Search, filter and open the records available to your account."],
  intake: ["spark", "Intake assistant", "Prepare an intake", "Write down what was reported, check a draft, then file the incident."],
  chat: ["chat", "Ask the assistant", "Ask the assistant", "Ask about your records. Every answer cites the records it relied on."],
  history: ["history", "Agent history", "Agent history", "Your drafts, their sources, and the review decisions you made."],
  settings: ["sync", "Connections", "Workspace connections", "Database, cloud sync and draft provider status for this server."],
};

// Barangay administration lives in the same workspace as the desk, so staff never switch sites.
export const barangayPages = {
  records: ["shield", "Digital blotter", "Digital blotter", "Every record in the barangay register, latest first. Encode official blotters here."],
  residents: ["file", "Resident reports", "Resident reports", "Verify resident accounts, find submissions by receipt ID and review them."],
  analytics: ["pin", "Spatial analytics", "Spatial analytics", "Where and when incidents cluster, from the records in your access."],
  trends: ["history", "Incident trends", "Incident trends", "Track recorded incidents by date, category, and status."],
  reports: ["print", "Reports", "Reports", "Print and export official documents. They contain confidential incident details."],
  notices: ["bell", "Advisories", "Safety advisories", "Write, review and publish advisories for the community kiosk."],
};

export const allPages = { ...deskPages, ...barangayPages };
export const workspaceHome = "/dashboard.html";

const dateFormat = new Intl.DateTimeFormat("en-PH", { timeZone: "Asia/Manila", weekday: "short", month: "short", day: "numeric" });

export function Brand({ href = workspaceHome }) {
  return <a className="brand" href={href}><span className="brand-mark"><Icon name="folder" /></span>BlotterSync</a>;
}

function initials(name = "") {
  return name.split(/\s+/).filter(Boolean).slice(0, 2).map(part => part[0]).join("").toUpperCase();
}

function NavGroup({ label, heading, pages, current, counts, go, canViewTrends, children }) {
  return <nav aria-label={label} className="nav-group">
    <p className="nav-heading">{heading}</p>
    {Object.entries(pages).filter(([key]) => key !== "trends" || canViewTrends).map(([key, [icon, name]]) => {
      const props = { className: "nav-button" + (key === current ? " active" : ""), "aria-current": key === current ? "page" : undefined };
      const count = counts[key];
      const inner = <><Icon name={icon} />{name}{count?.value > 0 && <span className={"nav-count" + (count.attention ? " attention" : "")}
        title={count.label}>{count.value}</span>}</>;
      return go
        ? <button key={key} type="button" {...props} onClick={() => go(key)}>{inner}</button>
        : <a key={key} {...props} href={workspaceHome + "#" + key}>{inner}</a>;
    })}
    {children}
  </nav>;
}

// The one frame every signed-in page shares: sidebar, sticky top bar and the page body.
export function Shell({ me, sync, current, label, onNavigate, counts = {}, onSignOut, children, footer = true }) {
  const [menu, setMenu] = useState(false);
  useEffect(() => {
    if (!menu) return;
    const close = event => { if (event.key === "Escape") setMenu(false); };
    window.addEventListener("keydown", close);
    return () => window.removeEventListener("keydown", close);
  }, [menu]);
  function go(key) {
    setMenu(false);
    onNavigate(key);
  }
  return <div className="app-shell">
    <aside id="sidebar" className={"sidebar" + (menu ? " open" : "")} aria-label="Main">
      <Brand />
      <div className="barangay"><Icon name="pin" /><span>Barangay Malanday<small>{me?.role === "Admin" ? "Administrator" : "Officer workspace"}</small></span></div>
      <NavGroup label="Workspace" heading="Desk" pages={deskPages} current={current} counts={counts} go={onNavigate && go} />
      <NavGroup label="Barangay" heading="Barangay" pages={barangayPages} current={current} counts={counts} go={onNavigate && go} canViewTrends={me?.role === "Admin"}>
        <a className="nav-button" href="/kiosk.html"><Icon name="external" />Community kiosk</a>
      </NavGroup>
      <div className="sidebar-bottom">
        <div className="desk-note"><Icon name="check" /><p>Drafts require review<small>Check each draft against its source before you accept it.</small></p></div>
        {me && <div className="profile"><span className="avatar" aria-hidden="true">{initials(me.name)}</span>
          <div><strong>{me.name}</strong><small>{me.role}</small></div>
          <button className="icon-button" type="button" aria-label="Sign out" title="Sign out" onClick={onSignOut}><Icon name="logout" /></button></div>}
      </div>
    </aside>
    {menu && <button type="button" className="menu-scrim" aria-label="Close navigation" tabIndex={-1} onClick={() => setMenu(false)} />}
    <div className="main-shell">
      <header className="topbar">
        <div className="breadcrumb">
          <button type="button" className="icon-button mobile-only" aria-label="Toggle navigation"
            aria-expanded={menu} aria-controls="sidebar" onClick={() => setMenu(open => !open)}><Icon name={menu ? "close" : "menu"} /></button>
          <span className="crumb-root">{Object.hasOwn(barangayPages, current) ? "Barangay" : "Desk"}</span><span className="slash" aria-hidden="true">/</span><strong>{label}</strong>
        </div>
        <div className="topbar-right"><SyncLabel sync={sync} /><span className="topbar-date">{dateFormat.format(new Date())}</span></div>
      </header>
      {children}
      {footer && <footer className="workspace-footer"><span>BlotterSync · Barangay Malanday</span><span>Times shown in Philippine time</span></footer>}
    </div>
  </div>;
}
