# Rebus Alterations Background Runner

This module processes alteration plans in the background using a Rebus dispatcher and handler on the shell's work bus.
Like the MassTransit integration it sends each alteration job to a single queue, so exactly one instance of the shell runs it, and a broker persists the message.
Nothing is broadcast.
