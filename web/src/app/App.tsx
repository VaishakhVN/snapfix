import { Navigate, Route, Routes } from "react-router";
import { ChangePasswordPage } from "../features/auth/ChangePasswordPage";
import { LoginPage } from "../features/auth/LoginPage";
import { RequireAuth } from "../features/auth/RequireAuth";
import { AccountsPage } from "../features/accounts/AccountsPage";
import { JobsPage } from "../features/jobs/JobsPage";
import { AssistantPage } from "../features/assistant/AssistantPage";
import { CounterRoute } from "../features/counter/CounterPage";
import { AvailabilityPage } from "../features/availability/AvailabilityPage";
import { BookingsPage } from "../features/bookings/BookingsPage";
import { WorkOrderPage } from "../features/workOrders/WorkOrderPage";
import { WorkOrdersPage } from "../features/workOrders/WorkOrdersPage";
import { ClosuresPage } from "../features/closures/ClosuresPage";
import { ConversationRoute } from "../features/inbox/ConversationPage";
import { InboxPage } from "../features/inbox/InboxPage";
import { HoursPage } from "../features/hours/HoursPage";
import { ServicesPage } from "../features/services/ServicesPage";
import { ProfilePage } from "../features/shop/ProfilePage";
import { SimulatorRoute } from "../features/simulator/SimulatorPage";
import { PartPage } from "../features/stock/PartPage";
import { StockPage } from "../features/stock/StockPage";
import { ShopHomePage } from "../features/shop/ShopHomePage";

export function App() {
  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />
      <Route path="/counter" element={<CounterRoute />} />
      <Route element={<RequireAuth />}>
        <Route path="/" element={<ShopHomePage />} />
        <Route path="/inbox" element={<InboxPage />} />
        <Route path="/inbox/:id" element={<ConversationRoute />} />
        <Route path="/simulator" element={<SimulatorRoute />} />
        <Route path="/bookings" element={<BookingsPage />} />
        <Route path="/work-orders" element={<WorkOrdersPage />} />
        <Route path="/work-orders/:id" element={<WorkOrderPage />} />
        <Route path="/stock" element={<StockPage />} />
        <Route path="/stock/:id" element={<PartPage />} />
        <Route path="/availability" element={<AvailabilityPage />} />
        <Route path="/settings/profile" element={<ProfilePage />} />
        <Route path="/settings/hours" element={<HoursPage />} />
        <Route path="/settings/closures" element={<ClosuresPage />} />
        <Route path="/settings/services" element={<ServicesPage />} />
        <Route path="/settings/assistant" element={<AssistantPage />} />
        <Route path="/settings/accounts" element={<AccountsPage />} />
        <Route path="/settings/jobs" element={<JobsPage />} />
        <Route path="/account/password" element={<ChangePasswordPage />} />
      </Route>
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}
