# Architectural change control

Every application modification requires a comparison with the approved Master Blueprint, applicable flowcharts, behavioral contracts and state transitions. This includes emergency corrections, platform-specific work, refactoring, features and maintenance.

1. Name the requirement IDs, components, decision points, diagrams and transition rows affected. Identify the last explicit owner decision when specifications differ.
2. Describe the existing contract, observed deviation, proposed implementation and consequences for callers, stored state, other targets and user-visible behavior.
3. Obtain owner approval before intentionally changing established behavior. Record the decision and its scope with the change. Restore established behavior directly when the correction is already authorized.
4. Update the affected diagrams, specifications, transition rows and regression mappings. Keep original source documents intact. Never revise the specification to justify an implementation defect.
5. Include documentation, implementation and corresponding executable regression assertions in the same reviewable changeset. Separate local commits may form one changeset. Record failing-before and passing-after evidence where practical.
6. Exercise the normal entry point and verify observable outcomes. Distinguish automated shared logic, simulated transport, simulator, native physical-device and owner acceptance. Record platform, configuration, input, expectation, actual result and supporting evidence for each test. List untested requirements explicitly.
7. Compare the resulting code with the approved design. Any disagreement, unresolved conflict or required missing evidence keeps the increment open. Owner approval is required for merge, deployment, submission or publication.

Any new user-facing information, control, indicator or layout change requires explicit owner approval. Compare visible changes with the approved presentation and record the scope of approval before implementation.

## Required in every execution report

- Does the change affect a program flowchart? Identify the diagram and transition if it does.
- Does approved behavior change? Cite the owner's decision for any intentional change.
- Which architectural requirements apply? List the relevant IDs and component responsibilities.
- Which documentation and regression tests were updated? Identify the changes and the checks actually run.
- Does the implementation agree with the specifications? State the supporting observations and any remaining unknowns.
