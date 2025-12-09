import React from 'react'
import Chat from '../components/Chat'
import { ControlPanel } from '../components/ControlPanel'
import { TwoColumnLayout } from '../components/TwoColumnLayout'

export default function MainPage() {
    return (
        <TwoColumnLayout
            left={<ControlPanel />}
            right={<Chat />}
        />
    )
}