import { lazy, Suspense } from 'react';
import { createRoot } from 'react-dom/client';
import { AutoLayout, PolyThemeProvider, Spinner } from 'polyui';
import 'polyui/styles.css';
import './styles.css';
import { ViewerPage } from './viewer-page';

const AdminPage = lazy(() => import('./admin-page'));
const isAdmin = window.location.pathname.replace(/\/$/, '') === '/admin';

if (isAdmin) document.title = '管理 · PhotoViewer';

createRoot(document.getElementById('root')!).render(
  <PolyThemeProvider defaultTheme={isAdmin ? 'system' : 'dark'} applyToDocument>
    <Suspense fallback={
      <AutoLayout withoutAnimation={!isAdmin} className="center-page" width={{ fixed: '100%' }}
        horizontalAlignment="center" verticalAlignment="center">
        <Spinner label="正在加载" />
      </AutoLayout>
    }>
      {isAdmin ? <AdminPage /> : <ViewerPage />}
    </Suspense>
  </PolyThemeProvider>,
);
