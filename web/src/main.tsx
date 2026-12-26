import '@fontsource/barlow/400.css';
import '@fontsource/barlow/500.css';
import '@fontsource/barlow/600.css';
import './global.css';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { createBrowserRouter } from 'react-router';
import { RouterProvider } from 'react-router/dom';
import { ApiError } from './api/client';
import { routes } from './App';

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      // Fail at once while offline, so the screen can say so. By default a request would wait silently.
      networkMode: 'always',
      refetchOnReconnect: true,
      // Asking again does not help if the API answered that something is wrong with the request.
      retry: (failures, error) => failures < 2 && !(error instanceof ApiError && error.status !== null && error.status < 500),
    },
    // Never send a change twice, and never save one up while offline to send it later.
    mutations: { retry: 0, networkMode: 'always' },
  },
});

const router = createBrowserRouter(routes);

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <RouterProvider router={router} />
    </QueryClientProvider>
  </StrictMode>,
);
