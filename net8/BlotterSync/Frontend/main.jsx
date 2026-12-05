import React from "react";
import { createRoot } from "react-dom/client";
import { IconLibrary } from "./icons";
import { Workspace } from "./workspace";
import { Kiosk } from "./public";
import "./styles.css";

// The administrator dashboard and the officer desk are one workspace.
const pages = { admin: Workspace, kiosk: Kiosk, workspace: Workspace };
const Page = pages[document.body.dataset.page] || Workspace;
createRoot(document.getElementById("app")).render(<>
  <IconLibrary />
  <a className="skip-link" href="#main">Skip to content</a>
  <Page />
</>);
