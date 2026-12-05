import { useEffect, useRef, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { ArrowUpRight, Folder, LogOut, Menu, X } from 'lucide-react';
import { api } from './api';
import { Home, PublicPage } from './Public';
import { Login, Register, Resident } from './Resident';
import { Staff } from './Staff';
import { PagesCases } from './PagesCases';
import { Page } from './ui';
import './styles.css';

const navigation = [
  ['/advisories', 'Advisories'], ['/hotlines', 'Emergency contacts'], ['/trends', 'Incident trends'],
  ['/resident', 'Residents'], ['/staff', 'Staff workspace'],
];
const pagesDemo = import.meta.env.VITE_PAGES_DEMO === 'true';
const hostedFixtureDemo = import.meta.env.VITE_HOSTED_FIXTURE_DEMO === 'true';
// Staff work in the shared workspace the API server hosts; the static demo keeps its sample cases.
const staffWorkspace = pagesDemo ? '#/staff' : '/dashboard.html';
const getRoute = () => location.hash.slice(1) || '/';
const inArea = (route, prefix) => route === prefix || route.startsWith(prefix + '/');

function App() {
  const [route, setRoute] = useState(getRoute);
  const [session, setSession] = useState(null);
  const [menu, setMenu] = useState(false);
  const toggle = useRef(null);
  const main = useRef(null);
  useEffect(() => {
    function onNavigate() {
      if (location.hash === '#main') return;
      setRoute(getRoute());
      setMenu(false);
      window.scrollTo(0, 0);
      requestAnimationFrame(() => main.current?.focus());
    }
    window.addEventListener('hashchange', onNavigate);
    return () => window.removeEventListener('hashchange', onNavigate);
  }, []);

  async function onLogin(token, kind) {
    const profile = await api(kind === 'staff' ? 'Auth/Me' : 'resident/profile', { token });
    setSession({ kind, token, profile });
    if (!inArea(route, '/' + kind)) location.hash = '/' + kind;
  }
  function signOut() {
    setSession(null);
    setMenu(false);
    location.hash = '/';
  }

  let content;
  if (route === '/') content = <Home />;
  else if (navigation.slice(0, 3).some(([path]) => route === path)) content = <PublicPage route={route} />;
  else if (pagesDemo && inArea(route, '/staff')) content = <PagesCases />;
  else if (pagesDemo && inArea(route, '/resident')) content = <Page label="Demo" title="Resident services" back="/"><p className="notice">Sign-in and incident submissions require the BlotterSync API.</p></Page>;
  else if (hostedFixtureDemo && route === '/resident/register') content = <Page label="Test environment" title="Resident registration unavailable" back="/resident"><p className="notice">Use a supplied synthetic resident account for this demo.</p></Page>;
  else if (route === '/resident/register' && session?.kind !== 'resident') content = <Register />;
  else if (inArea(route, '/resident')) content = session?.kind === 'resident' ?
    <Resident key={route} route={route} session={session} /> : <Login key="resident" kind="resident" onLogin={onLogin} />;
  else if (inArea(route, '/staff')) content = session?.kind === 'staff' ?
    <Staff key={route} route={route} session={session} /> : <Login key="staff" kind="staff" onLogin={onLogin} />;
  else content = <Page label="BlotterSync" title="Page unavailable" back="/" />;

  return <div className="site">
    <a className="skip-link" href="#main" onClick={event => { event.preventDefault(); main.current?.focus(); main.current?.scrollIntoView(); }}>Skip to content</a>
    <header className="site-header">
      <div className="wrap header-inner">
        <a href="#/" className="brand"><span className="brand-icon"><Folder size={16} strokeWidth={2.25} aria-hidden="true" /></span>BlotterSync</a>
        <button className="button secondary menu-button" ref={toggle} aria-controls="navigation" aria-expanded={menu}
          onClick={() => setMenu(!menu)}>{menu ? <X size={18} aria-hidden="true" /> : <Menu size={18} aria-hidden="true" />} Menu</button>
        <nav id="navigation" aria-label="Main" data-open={menu}
          onKeyDown={event => { if (event.key === 'Escape' && menu) { setMenu(false); toggle.current?.focus(); } }}>
          {navigation.map(([path, title]) => <a key={path} className={path === '/staff' ? 'staff-link' : ''}
            aria-current={inArea(route, path) ? 'page' : undefined} href={path === '/staff' ? staffWorkspace : '#' + path} onClick={() => setMenu(false)}>{pagesDemo && path === '/staff' ? 'Sample cases' : title}
            {path === '/staff' && <ArrowUpRight size={16} aria-hidden="true" />}</a>)}
          {session && <button className="text-button" onClick={signOut}><LogOut size={16} aria-hidden="true" /> Sign out</button>}
        </nav>
      </div>
    </header>
    {pagesDemo && <div className="wrap"><p className="notice">Static demo with synthetic data. Live barangay services are unavailable here.</p></div>}
    {hostedFixtureDemo && <div className="wrap"><p className="notice">Test environment. Use fictional details only. Test submissions can reset when the service restarts.</p></div>}
    <main id="main" tabIndex={-1} ref={main}>{content}</main>
    <footer className="site-footer"><div className="wrap"><strong>BlotterSync</strong><span>Barangay Malanday</span></div></footer>
  </div>;
}

createRoot(document.getElementById('root')).render(<App />);
