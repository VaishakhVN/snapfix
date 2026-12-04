import { PageLayout } from "../../app/PageLayout";
import { Appointments } from "./Appointments";
import { Requests } from "./RequestReview";

export function BookingsPage() {
  return (
    <PageLayout>
      <h1>Requests and appointments</h1>
      <Requests />
      <Appointments />
    </PageLayout>
  );
}
