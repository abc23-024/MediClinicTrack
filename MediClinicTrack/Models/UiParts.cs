namespace MediClinicTrack.Models;

// Small models for shared dashboard pieces (Views/Shared/_StatTile, _NotBuilt).

// IconTone: "" (blue), "teal" or "danger". Id lets tests and screen readers find the number.
// Href: when set, the whole tile is a link to the list behind the number.
public record StatTile(string Label, int Value, string Note, string Icon, string Id, string IconTone = "", string? Href = null);

// A clearly-marked panel for parts of the wireframes that need data this prototype
// doesn't have (appointments, follow-ups, audit log). Never shows made-up numbers.
public record NotBuiltPanel(string Heading, string Text);
