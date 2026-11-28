# Tenant isolation

## ADDED Requirements

### Requirement: Tenant context is trusted

The system SHALL derive the effective tenant from a trusted authenticated context and SHALL NOT treat a client-supplied tenant identifier as proof of authorization.

#### Scenario: Client submits a different tenant identifier
- **GIVEN** an authenticated user associated with tenant A
- **WHEN** the user submits a request containing tenant B
- **THEN** the system SHALL retain the trusted tenant A context
- **AND** SHALL NOT return or modify tenant B data

### Requirement: Tenant resource isolation

The system SHALL verify that every tenant-scoped resource accessed by a user belongs to a tenant the user is authorized to access.

#### Scenario: User requests another tenant resource
- **GIVEN** a user authorized for tenant A
- **AND** a resource belonging to tenant B
- **WHEN** the user requests the resource by identifier
- **THEN** the system SHALL deny the request without disclosing protected resource contents

### Requirement: Tenant isolation in background processing

The system SHALL preserve tenant context and authorization constraints in background and asynchronous processing.

#### Scenario: Background job processes tenant-scoped data
- **GIVEN** a job scoped to tenant A
- **WHEN** it reads or modifies tenant-scoped data
- **THEN** queries and writes SHALL remain scoped to tenant A
